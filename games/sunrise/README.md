# Sunrise, as a second module

> **UNOFFICIAL.** Rook is not affiliated with or endorsed by the Sunrise project. Sunrise is a separate product, not bundled with Rook. This module carries no Sunrise logo: the upstream licence forbids it.

Sunrise is Minecraft: Java Edition 26.3 rewritten in Rust, with its own game archive, `.smod` content/mod system and prepared resources. It has no JVM; Java mod compatibility comes from carrying data/assets into Sunrise content mods. `rl` owns Sunrise installation (downloads published game archive, prepares resources from Mojang public files, manages instances, starts `sunrise-client`); the Sunrise launcher is neither installed nor invoked. Commands live in independent `Re.Module.Sunrise` under `rl sunrise`; core stays game-free.

## Minecraft ownership

Sunrise preparation consumes Minecraft Java files, so the upstream ownership rule applies:

- `prepare`, `setup` and `play` (online or `--offline`) require a Microsoft account owning Minecraft: Java Edition selected. Sign in with a provider advertising official Java session: `rl account login-capability minecraft:java-session`; select via `rl account use NAME --for sunrise` (a `minecraft` or launcher-wide selection is fallback when no Sunrise binding). No account-free prepare/play; offline account or session without official capability does not satisfy the gate. `rl sunrise install` fetches only the published Sunrise archive and is the one setup step not downloading Mojang files. Offline Play still requires the licensed account; only drops online session.

## What rl owns

| Step | Behaviour |
|---|---|
| Install | `install --allow-network --allow-write` downloads public `sunrise-linux-x86_64.tar.gz` (or platform archive) from published release, verifies SHA-256 against `SHA256SUMS` (after verifying `SHA256SUMS.sig`/`SHA256SUMS.v2.sig` with pinned Sunrise release key; invalid/missing signature refuses), extracts under product data and marks installed. Newest build discovered from GitHub public release Atom feed (no rate-limited API); `--build TAG` uses public download URL directly. Nothing fetched/written without both consent flags. |
| Prepare | Reads build `research-lock.json`, downloads matching Minecraft version JSON, client/server jars, libraries, assets from Mojang (SHA-1 verified from version JSON/asset index), runs shipped `sunrise-prepare`. Requires licensed Microsoft account. Reuses managed/system JDK or downloads Eclipse Temurin via shared GameKit Java provisioner if no Java 25+. Unsafe library/asset path in remote metadata refused before leaving cache. |
| Setup | Runs install+prepare with live progress; same ownership proof; shortest first-run path, separate commands remain for retries/explicit builds. |
| Instances | Default `sunrise` and named instances in Rook state; `create`/`select`/`remove`; game folders hold saves, options, local content. |
| Play | Session from selected `minecraft:java-session` account: read-once Minecraft session file with provider `user-type`; `--offline` starts with local player name and no session (still requires licensed account). Kernel starts `<data>/sunrise/versions/<tag>/sunrise-client --resources <prepared>` with `SUNRISE_HOME` and `SUNRISE_SESSION_FILE` or `SUNRISE_PLAYER_NAME`; no inner launch. |
| Content/saves | Content rows from `sunrise-mods/` (`.smod` zip with root `sunrise-mod.toml`, or folder) and `sunrise-native-mods/`; row id/version from manifest, top-level `[dependencies]` ids, `side` fact. `sunrise-mods.txt` switches: explicit `mod.<id>:true|false` wins, else manifest `default_enabled` (as game loader); writes only switch lines, preserving comments/bindings/other lines. Unreadable manifest listed with `file:content/<name>` fallback and `manifest=unreadable` (cannot switch). `rl saves` declares each instance `saves/` root (snapshots/restores); `options.txt` excluded (file). Played time/last-played from platform ledger `IPlayStats` (also published as Activity), zero for no sessions. |
| Diagnostics/captures | `diagnose` reads `logs/latest.log` + newest `crash-reports/crash-*-client.txt`, bounded/redacted; findings for crash report, missing/damaged/stale prepared files, Java prep runtime, native-mod failures, mod dependency refusals, rejected sessions. Captures index `screenshots/` and recursive `screenshots/debug/` per instance, PNG only. |

```text
rl sunrise status | install | prepare | setup [--allow-network --allow-write] [--build TAG] [--java-home PATH]
rl sunrise instances | create NAME | select INSTANCE | remove INSTANCE | show INSTANCE
rl sunrise play [INSTANCE] [--offline] [--username NAME] [--allow-launch]
rl sunrise versions [--available --allow-network] | accounts | mods [INSTANCE] | packs [INSTANCE]
rl sunrise import NAME --from PATH [--kind port|pack] | server command
```

`status` shows install root, selected build, prepared state, selected instance, Play session and exact next command including consent flags. `install`/`prepare`/`setup` refuse before request/write without both `--allow-network` + `--allow-write`; stream progress on stderr (nothing under `--json`). `versions --available` reads release feed (needs network). `play` describes process by default; `--allow-launch` starts.

## Layout

```text
$XDG_DATA_HOME/rook/sunrise/
  versions/<tag>/             installed game archive; versions/selected = tag
  game/                       default instance folder
  instances/<id>/             named instance folders
  cache/minecraft/<version>/  Mojang JSON, jars, libraries, assets (rebuildable)
  runtime/<version>/          managed Adoptium JDK when downloaded
  instances.json              local instance list
```

`versions` classifies tags by shape: moving `nightly`, dated `nightly-<date>`, `dev-<date>-<short sha>`, stable `<minecraft>-<semver>` (e.g. `26.3-0.1.0`). Launcher/SDK/mod-tool releases (`launcher@...`, `sdk-...`, `mod-tool`) and bare `v1.4.1` are not game builds. Does not read `sunrise-release.json` for channel/build id; moving `nightly` keeps its name.

## Limits and verification

- Network for install/prepare (prep ~1.2 GB; archive ~78 MB); Vulkan-capable Linux; online Play needs Microsoft account with official `minecraft:java-session` owning Java Edition (a Minecraft-only session capability is neither Sunrise session nor ownership proof); offline Play single-player only.
- Ported instances are full copies (`import` copies source folder into `instances/<id>`, records `port` or `pack`; source never linked/modified; non-empty target, duplicate id/name, reparse point or source inside launcher root refused). Imported copies launch like own instances; no mod projection/conflict merging. `packs` conservatively lists local `.smodpack`/`.pack`/`.zip` archives in selected instance (Sunrise documents `.spack`; these names are not official pack model). `server command` previews selected `sunrise-server` path, refuses without build/entrypoint, never starts server.
- Claims local snapshots, `saves` root, captures, diagnostics, local content listing/switching, local pack archives, server preview, ported copies. Does not claim signed registry catalog, remote pack browser, mod projection or supervised Sunrise server; never reads Sunrise launcher account store/instances/JSON contract; every status surface marks integration unofficial.

```bash
dotnet test tests/Re.Module.Sunrise.Tests
dotnet test tests/Re.Eco.Sunrise.Tests
./gate.sh
```

Ecosystem tests cover install/prepare, archive/path containment, instance state/session projection; module tests cover parser/dispatcher/registration/launch adapter with temporary paths, canned HTTP, in-memory account directory and fake Java probe.
