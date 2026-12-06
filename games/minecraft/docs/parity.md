# Minecraft parity with Prism

This is a capability audit, not a compatibility claim. It records what the module actually owns,
what the shared platform owns, and what is still deliberately missing. A row is "shipped" only when
the command exists, the ecosystem code is exercised by the hermetic gate, and the product surface
is named below.

## Shipped

| Area | Rook surface | Notes |
|---|---|---|
| Instances | `instance create/list/show/use/rename/delete/configure/copy/set-version`, `instance group ...`, `instance note ...` | Copy duplicates the game directory, descriptor, mod/pack/Java desired state and snapshot manifests; symlinked entries are skipped. `set-version` keeps user data and the storage root but clears the install seal, so a plan/install follows. |
| Install/repair | `instance plan/install/repair` | Governed per-file fetches with published size and digest, staged and journalled by the kernel. |
| Launch | `instance launch`, `play` | Managed/discovered/explicit Java, heap, window, fullscreen, auto-join, extra JVM arguments, environment, pre-launch and post-exit hooks. ReLib describes the exact `ProcessLaunchConfig`; the approved command is compared and started verbatim, with no placeholder argument list. |
| Java | `java list/select/install/doctor` | Managed Mojang/Adoptium runtime install is reconciled through the same content path and promoted only after a successful apply. |
| Loaders | Catalog + installation | Vanilla, Fabric, Quilt, Forge, NeoForge and LiteLoader metadata through ReLib's meta sources. Native selection (legacy maps and modern standalone classifier libraries) is ReLib's and the install plan and launch target share it. |
| Versions | `version list/show/refresh` | Game and loader catalogs from the same metadata source the install and launch paths use; `refresh` proves the source is reachable before replacing the governed snapshot. |
| Accounts | Shared account broker | Microsoft, Ely.by and offline identities; the module consumes sessions and never owns provider credentials. |
| Mods | `mod search/add/list/enable/disable/remove/update` | Modrinth search; CurseForge joins with `RELIB_CURSEFORGE_API_KEY`. The desired-state planner resolves required dependency closures and refuses conflicting pins. |
| Modpacks | `pack inspect/import/export`, `pack search/install` | mrpack, Prism/MultiMC and CurseForge import; deterministic mrpack/Prism/CurseForge export written through a sibling temp and renamed only after the archive is complete; an existing destination is refused unless `--replace`. Modrinth discovery verifies the exact `.mrpack` digest and size before import. mrpack, Prism/MultiMC and CurseForge archives are read by ReLib's inspectors; the module supplies the keyed CurseForge resolver and owns the platform limits that turn the result into effects. |
| Worlds | `world list/show/export/import/backup/backups/delete` | `level.dat` is read by a bounded NBT reader for level name, seed, version, game type, difficulty, hardcore and last-played; zips are confined and bounded on import. |
| Resource packs | `resourcepack list/add/remove/enable/disable` | `options.txt` is edited only when its `resourcePacks` line is a JSON string array; the rest of the file is preserved. |
| Shader packs | `shaderpack list/add/remove` | Listing also reports the pack currently named in `optionsshaders.txt`; selection is intentionally not rewritten because Iris and OptiFine use different options files. |
| Logs and crashes | `logs list/show`, `crash list/show` | Bounded tails, gzip log archives, crash description/time/version/cause/top frame; no upload or network read. |
| Snapshots | `snapshot create/list/restore/delete` | Content-addressed capture of user-owned subtrees; a restore takes an automatic safety snapshot first. |
| Content store | `store collect` | Dry run by default; deletes only blobs no instance, pack, mod generation, managed runtime or snapshot still names. |
| Sharing | `rl share` through `MinecraftShareGame` | A captured instance becomes a deterministic mrpack attachment; apply recreates the same instance shape. |

## Platform-owned, not reimplemented here

- Download transport, consent broker, per-file verification, atomic staging, journal, recovery and
  the process supervisor live in `Re.Kernel`/`Re.Application`, not in the game module.
- Account login/refresh, secret storage and the account picker live in the account modules.
- The terminal presentation, typed JSON envelope, prompt bridge and daemon-attach views live in the
  shared product surface. Minecraft supplies facts and typed payloads.
- Module trust, signatures, registry resolution and updates live in the launcher's module manager.

## Missing or deliberately narrower than Prism

| Area | Gap | Why it is not claimed |
|---|---|---|
| Full instance bundle | `pack export --format prism` exports the desired-state pack, not an arbitrary instance directory with saves/config. | A byte-for-byte arbitrary-instance export needs a separate archive contract and exclusion policy; `share` and `snapshot` cover the current supported paths. |
| OptiFine / arbitrary jar mods | Not installable. | These are not meta-launcher components the engine can resolve with digest authority; supporting them safely needs a separate external-component policy. |
| Loader update automation | No "latest loader for this Minecraft version" command. | The catalog can list versions, but updating a live instance has the same reinstall semantics as instance version edit. |
| CurseForge/FTB/Technic pack browsing | No in-launcher browser. | Local CurseForge/Technic imports exist; remote discovery needs provider-specific APIs, keys and terms. Modrinth is the shipped pack browser. |
| Shader selection | Add/remove/list only. | Iris and OptiFine disagree about their options file; rewriting the wrong one corrupts a working selection. |
| Log upload / mclo.gs | None. | Uploading a log is a network egress with its own consent, retention and privacy questions; the reader is local and read-only. |
| Live log follow | `logs show` is a snapshot tail. | A follow mode needs a long-running command session and a cancellation/pagination contract; the daemon already owns long-running operations, but this surface is not wired. |
| World NBT editing | Read-only projection. | Editing `level.dat` would need a full NBT writer and a rollback policy; Prism exposes only a few fields, and this module deliberately does not write game saves. |
| Download pause/resume/speed limit | Not exposed. | The kernel can resume a journaled operation, but there is no per-transfer pause control or bandwidth policy in the product surface. Prism's downloader is more granular. |
| Screenshots viewer, skin rendering, server list | Not in this module. | The shared desktop surface and account modules own those panes; the Minecraft module has no typed payload for them yet. |
| Wrapper commands / tray / Discord presence | None. | Platform/desktop features, not a game ecosystem feature. |
| Global Minecraft settings | Per-instance only. | New instances start from fixed defaults; there is no per-game default-memory/JVM preset surface in the module. |

## Verification

The hermetic proof is the repository gate:

```bash
cd rook-games && ./gate.sh
```

It builds every game, runs every unit suite (including the ecosystem's world NBT/archive,
diagnostics, pack browser, content-pack and instance-copy tests and the module host suite for the
command surface, daemon registrations, sharing and netplay seams), packages the module and rebuilds
the child registry.
The opt-in live path remains `rook/scripts/check-minecraft-live.sh`; it proves a real JVM fetch and
client launch, not the new filesystem-only commands. The CLI smoke used during this change exercised
`world list/show/export/backup/backups/import`, `logs show`, `crash list/show`, `resourcepack
list/add/enable/remove`, `shaderpack list/remove`, `instance copy`, and a live `pack search` against
Modrinth on a throwaway `XDG_DATA_HOME`.
