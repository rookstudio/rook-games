# Sunrise, as a second module

Sunrise is Minecraft: Java Edition 26.3 rewritten in Rust. It ships its own game archive, its own
`.smod` content and mod system, and its own prepared resources. It has no JVM and its Java mod
compatibility comes from carrying data and assets into Sunrise content mods.

`rl` owns the Sunrise installation: it downloads the published game archive, prepares its resources
from Mojang's public files, manages local instances and starts `sunrise-client` directly. The
Sunrise launcher is not installed and is not invoked. The commands live in the independent
`Re.Module.Sunrise` module and are mounted under `rl sunrise`; the launcher core does not reference
Sunrise.

## What rl owns

| Step | Behaviour |
|---|---|
| Install | `rl sunrise install --allow-network --allow-write` downloads the public `sunrise-linux-x86_64.tar.gz` (or the platform's archive) from the published release, verifies its SHA-256 against `SHA256SUMS`, extracts it under the product data folder and marks the build installed. It discovers the newest game build from GitHub's public release Atom feed, avoiding the rate-limited API; an explicit `--build TAG` uses its public download URL directly. Nothing is fetched or written without both consent flags. |
| Prepare | `rl sunrise prepare --allow-network --allow-write` reads the build's `research-lock.json`, downloads the matching Minecraft version JSON, client/server jars, libraries and asset objects from Mojang, then runs the `sunrise-prepare` tool shipped in the game archive. It downloads a Java runtime if no Java 25+ is available. An unsafe library or asset path in the remote metadata is refused before it can leave the cache. |
| Setup | `rl sunrise setup --allow-network --allow-write` runs install and prepare back to back with live progress. It is the shortest first-run path; the separate commands remain available for retries and explicit builds. |
| Instances | The default `sunrise` instance and named instances live in `rl`'s own state. `rl sunrise create`, `select` and `remove` manage them; their game folders hold saves, options and local content. |
| Session | A selected online account with the `minecraft:java-session` capability supplies a read-once Minecraft session file. Without one, `--offline` starts the game with an offline player name and no session. |
| Play | The kernel starts `<data>/sunrise/versions/<tag>/sunrise-client --resources <prepared>`, with `SUNRISE_HOME` and either `SUNRISE_SESSION_FILE` or `SUNRISE_PLAYER_NAME`. There is no inner launch. |
| Inspect | `present` reads local instance settings; `contain` describes the instance's game folder and seals user data; `mods` lists local `.smod` files. |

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
  runtime/java-<major>/       managed preparation JDK, when downloaded
  instances.json              local instance list
```

Installed builds and game folders are durable. The Minecraft cache is rebuildable; deleting it
makes the next `prepare` download the missing files again.

## Requirements and limits

- Network access for install/prepare; preparation downloads roughly 1.2 GB and the archive is about
  78 MB.
- A Vulkan-capable Linux system for the game.
- Online Play needs an online account with `minecraft:java-session` that owns Minecraft: Java
  Edition, selected through `rl account use NAME --for sunrise`. Microsoft currently supplies that
  capability; Ely.by's session flavor is Minecraft-only. Offline Play needs no account and is
  single-player only.
- Ported instances are full copies: `sunrise import` copies a source game folder into
  `instances/<id>` and records `port` or `pack`; the source launcher's data is never linked or
  modified. A non-empty target, duplicate id/name, reparse point or a source inside the launcher root
  is refused. Imported copies launch like own instances; mod projection/conflict merging is not
  attempted.
- `sunrise packs` lists local `.smodpack`, `.pack` and `.zip` archives inside the selected instance.
- `sunrise server command` previews the selected build's `sunrise-server` path and refuses when no
  build or entrypoint exists; it does not start a server.
- The installer verifies the archive's published SHA-256. Mojang files are verified against their
  SHA-1 hashes from the version JSON and asset index.
- `rl` claims local snapshots, local pack archives, server command preview and ported copies; it does
  not claim a remote pack browser, mod projection or a supervised Sunrise server.

## What is not claimed

Sunrise's own launcher remains a different product. `rl` does not read its account store, its
instances or its JSON contract. A person who already has a Sunrise launcher installation can keep
using it; `rl` uses its own `rook/sunrise` tree.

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
