# Sunrise, as a second module

> **UNOFFICIAL.** Rook is not affiliated with or endorsed by the Sunrise project. Sunrise is a
> separate product and is not bundled with Rook. This module carries no Sunrise logo: the upstream
> licence forbids using it.

Sunrise is Minecraft: Java Edition 26.3 rewritten in Rust. It ships its own game archive, its own
`.smod` content and mod system, and its own prepared resources. It has no JVM and its Java mod
compatibility comes from carrying data and assets into Sunrise content mods.

`rl` owns the Sunrise installation: it downloads the published game archive, prepares its resources
from Mojang's public files, manages local instances and starts `sunrise-client` directly. The
Sunrise launcher is not installed and is not invoked. The commands live in the independent
`Re.Module.Sunrise` module and are mounted under `rl sunrise`; the launcher core does not reference
Sunrise.

## Minecraft ownership

Sunrise and its preparation consume Minecraft: Java Edition files, so the upstream ownership rule
applies to this module:

- `rl sunrise prepare`, `rl sunrise setup` and `rl sunrise play` (online or `--offline`) work only
  while a Microsoft account that owns Minecraft: Java Edition is selected. Sign in first with a
  provider that advertises the official Java session capability:
  `rl account login-capability minecraft:java-session`; select it for Sunrise with
  `rl account use NAME --for sunrise`. A `minecraft` or launcher-wide selection is used as a
  fallback when no Sunrise-specific binding exists.
- There is no account-free prepare or Play path, and an offline account or a session without the
  official Java session capability does not satisfy the gate. `rl sunrise install` fetches only
  the published Sunrise archive and is the one setup step that does not download Mojang files.
- Offline Play still requires that licensed account; it only drops the online session.

## What rl owns

| Step | Behaviour |
|---|---|
| Install | `rl sunrise install --allow-network --allow-write` downloads the public `sunrise-linux-x86_64.tar.gz` (or the platform's archive) from the published release, verifies its SHA-256 against `SHA256SUMS`, extracts it under the product data folder and marks the build installed. It discovers the newest game build from GitHub's public release Atom feed, avoiding the rate-limited API; an explicit `--build TAG` uses its public download URL directly. Nothing is fetched or written without both consent flags. |
| Prepare | `rl sunrise prepare --allow-network --allow-write` reads the build's `research-lock.json`, downloads the matching Minecraft version JSON, client/server jars, libraries and asset objects from Mojang, then runs the `sunrise-prepare` tool shipped in the game archive. It requires a selected Microsoft account that owns Minecraft: Java Edition. It reuses a compatible managed/system JDK or downloads an Eclipse Temurin JDK through the shared GameKit Java provisioner if no Java 25+ is available. An unsafe library or asset path in the remote metadata is refused before it can leave the cache. |
| Setup | `rl sunrise setup --allow-network --allow-write` runs install and prepare back to back with live progress. It requires the same Microsoft ownership proof as prepare. It is the shortest first-run path; the separate commands remain available for retries and explicit builds. |
| Instances | The default `sunrise` instance and named instances live in `rl`'s own state. `rl sunrise create`, `select` and `remove` manage them; their game folders hold saves, options and local content. |
| Session | A selected account with the official `minecraft:java-session` capability supplies a read-once Minecraft session file with the provider-supplied `user-type`. `--offline` starts the game with a local player name and no session, but it still requires that same licensed account. |
| Play | The kernel starts `<data>/sunrise/versions/<tag>/sunrise-client --resources <prepared>`, with `SUNRISE_HOME` and either `SUNRISE_SESSION_FILE` or `SUNRISE_PLAYER_NAME`. There is no inner launch. |
| Inspect | `present` reads local instance settings; `contain` describes the instance's game folder and seals user data; `mods` lists installed content and native mods with their `sunrise-mod.toml` id, version, dependencies and real on/off state. |
| Content | `rl content list --game eco:sunrise` reads every instance's `sunrise-mods/` and `sunrise-native-mods/` entries. A `.smod` is a zip with a root `sunrise-mod.toml`; a mod may also be a folder holding that manifest. `rl content enable/disable` writes `mod.<id>:true|false` in `sunrise-mods.txt` and preserves every other line. Listing and switching are local; the signed registry catalog is not wired. |
| Saves | `rl saves list --game eco:sunrise` declares each instance's `saves/` folder as the `saves` root. Snapshots and restores use the platform save workflow. `options.txt` is a file, so the directory-only save contract does not include it. |
| Diagnostics | `rl diagnose --game eco:sunrise --instance INSTANCE` reads `logs/latest.log` and the newest `crash-reports/crash-*-client.txt`. Stable findings cover a crash report, missing/damaged/stale prepared files, the Java preparation runtime, native-mod failures, mod dependency refusals and rejected sessions. Reads are tail-bounded and token-redacted. |
| Captures | `rl captures list --game eco:sunrise` indexes `screenshots/` and the recursive `screenshots/debug/` folder for every instance. Only PNG files are declared. |

## Commands

```text
rl sunrise status
rl sunrise install --allow-network --allow-write [--build TAG]
rl sunrise prepare --allow-network --allow-write [--build TAG] [--java-home PATH]
rl sunrise setup --allow-network --allow-write [--build TAG] [--java-home PATH]
rl sunrise instances
rl sunrise create NAME
rl sunrise select INSTANCE
rl sunrise remove INSTANCE
rl sunrise show INSTANCE
rl sunrise play [INSTANCE] [--offline] [--username NAME] [--allow-launch]
rl sunrise versions [--available --allow-network]
rl sunrise accounts
rl sunrise mods [INSTANCE]
rl sunrise packs [INSTANCE]
rl sunrise import NAME --from PATH [--kind port|pack]
rl sunrise server command
```

`status` shows the local installation root, selected build, whether that build is prepared, the
selected instance, the Play session and the exact next command, including the consent flags.
`install`, `prepare` and `setup` are the networked setup steps; each refuses before any request or
write unless both `--allow-network` and `--allow-write` are given. Install and prepare stream live
progress on standard error (and nothing under `--json`). `versions --available` reads the release
feed and therefore needs `--allow-network`. `play` describes the process by default;
`--allow-launch` is the explicit consent that starts it.

## Data layout

```text
$XDG_DATA_HOME/rook/sunrise/
  versions/<tag>/             installed game archive
  versions/selected           selected build tag
  game/                       default instance's game folder
  instances/<id>/             named instance game folders
  cache/minecraft/<version>/  Mojang version JSON, jars, libraries and assets
  runtime/<version>/          managed Adoptium JDK, when preparation downloads one
  instances.json              local instance list
```

Installed builds and game folders are durable. The Minecraft cache is rebuildable; deleting it
makes the next `prepare` download the missing files again.

## Content and play time

Local content rows come from the game's own files, not a launcher database:

- A content mod lives in `sunrise-mods/`; a native source mod lives in
  `sunrise-native-mods/`. A `.smod` is a zip whose root holds `sunrise-mod.toml`; a folder holding
  that manifest is also a mod.
- The row id and version are the manifest's `id` and `version`. The manifest's top-level
  `[dependencies]` ids are the row's dependencies, and `side` is shown as a fact.
- `sunrise-mods.txt` beside `options.txt` holds the switches. An explicit `mod.<id>:true` or
  `mod.<id>:false` wins; without a line the manifest's `default_enabled` decides, as the game's
  loader does. The launcher writes only switch lines and leaves comments, `key.<id>.<name>` bindings
  and every other line untouched.
- A file whose manifest cannot be read is still listed, with a `file:content/<name>` fallback id
  and `manifest=unreadable`; it cannot be switched because it has no id.

`PlayedSeconds` and the last-played timestamp shown by `status`, `instances` and `show` are read
from the platform play ledger (`IPlayStats`) for `eco:sunrise`, and the game contribution publishes
the same play time as target/instance `Activity`. They are not stored in the instance record or
copied into target facts; a new instance with no sessions shows zero.

`versions` classifies a feed tag by its documented shape: the moving `nightly`, a dated
`nightly-<date>` build, `dev-<date>-<short sha>`, or a stable `<minecraft>-<semver>` tag such as
`26.3-0.1.0`. Launcher, SDK and mod-tool releases (`launcher@1.4.1`, `sdk-…`, `mod-tool`) and a bare
`v1.4.1` are not game builds. The module lists the tag it can install; it does not read
`sunrise-release.json` for a channel or build id, so a moving `nightly` row keeps that name.

## Requirements and limits

- Network access for install/prepare; preparation downloads roughly 1.2 GB and the archive is about
  78 MB.
- A Vulkan-capable Linux system for the game.
- Online Play needs a Microsoft account with the official `minecraft:java-session` capability that
  owns Minecraft: Java Edition, selected through `rl account use NAME --for sunrise`. Sign in with
  `rl account login-capability minecraft:java-session`; a Minecraft-only session capability is
  neither a Sunrise session nor ownership proof. Offline Play still needs that licensed account
  and is single-player only.
- Ported instances are full copies: `sunrise import` copies a source game folder into
  `instances/<id>` and records `port` or `pack`; the source launcher's data is never linked or
  modified. A non-empty target, duplicate id/name, reparse point or a source inside the launcher root
  is refused. Imported copies launch like own instances; mod projection/conflict merging is not
  attempted.
- `sunrise packs` lists local `.smodpack`, `.pack` and `.zip` archives inside the selected instance.
  Sunrise documents `.spack` as its modpack format; `.smodpack`/`.pack` are not official names, so
  this scan is a conservative file listing, not a pack or profile model.
- `sunrise server command` previews the selected build's `sunrise-server` path and refuses when no
  build or entrypoint exists; it does not start a server.
- The installer verifies `SHA256SUMS.sig` (or `SHA256SUMS.v2.sig` for an exact build) against the
  pinned Sunrise release key before trusting `SHA256SUMS`, then verifies the archive's published
  SHA-256 against that authenticated list. A missing or invalid signature refuses the install.
- Mojang files are verified against their SHA-1 hashes from the version JSON and asset index.
- `rl` claims local snapshots, the instance `saves` root, captures, diagnostics, local content
  listing/switching, local pack archives, server command preview and ported copies; it does not
  claim a signed registry catalog, remote pack browser, mod projection or a supervised Sunrise
  server.

## What is not claimed

Sunrise's own launcher remains a different product. `rl` does not read its account store, its
instances or its JSON contract. A person who already has a Sunrise launcher installation can keep
using it; `rl` uses its own `rook/sunrise` tree. This module does not display or redistribute the
Sunrise logo, and every status surface marks the integration unofficial.

## Verification

The module suite runs the shipping parser, dispatcher, module registration and launch adapter against
temporary product paths, canned HTTP, an in-memory account directory and a fake Java probe:

```bash
dotnet test tests/Re.Module.Sunrise.Tests
```

The ecosystem suite covers install/prepare, archive and path containment, instance state and
session projection. The repository gate runs both plus every other module suite:

```bash
dotnet test tests/Re.Eco.Sunrise.Tests
./gate.sh
```
