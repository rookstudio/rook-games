# Hytale, offline and official

This module installs the stock Hytale client without the official launcher, adds a separate
`rl hytale` surface, and can start the same client either offline or with an official Hytale
account. It never patches `HytaleClient` and never runs a local authentication server.

- **Offline play** passes a local name and UUID through the client's own `--auth-mode offline`.
  This is unverified against current client builds; some builds require an offline token. Hermetic
  tests assert the offline invocation carries no token arguments or secrets and that a client which
  exits for a missing offline token is reported as a failed launch, but no test proves a live client
  accepts the path. Official servers and account-bound services reject the identity.
- **Online play** signs in through Hytale's official OAuth flow, mints a fresh game session from
  the selected account, and passes the stock client its official identity and session tokens.
  The tokens are injected at the process boundary, never in a preview, journal or log.

An install still needs a Hytale account with game access, or a user-added mirror. Rook bundles no
mirror; you choose and trust the source yourself.

## What it discovers

| Source | Layout |
|---|---|
| Official launcher, Linux native | `$XDG_DATA_HOME/Hytale/install/<patchline>/package/game/latest` |
| Official launcher, Flatpak | `~/.var/app/com.hypixel.HytaleLauncher/data/Hytale/install/...` |
| Official launcher, Windows | `%APPDATA%\Hytale\install\<patchline>\package\game\latest` |
| Official launcher, macOS | `~/Library/Application Support/Hytale/install/...` |
| HyPrism | `$XDG_DATA_HOME/Hyprism/Instances/<id>/` with `Meta.json` |
| This module's installer | `$XDG_DATA_HOME/Hytale/install/<patchline>/package/game/latest` |
| hrs-launcher | `<root>/<patchline>/package/game/latest` |

A root is also read from `RL_HYTALE_ROOT`; one game directory can be named directly with
`RL_HYTALE_GAME_DIR`. Discovery only reads: a missing client is reported as missing, never
installed or repaired.

The bundled Java 25 runtime is found at `install/<patchline>/package/jre/latest/bin/java` for the
official launcher and at `Jre/` or `jre/` for the community layouts. `JAVA_HOME` and `PATH` are the
last fallbacks. `rl hytale instance java` runs `java -version` and refuses a runtime older than 25
before a launch starts. `rl hytale java install` can provision a launcher-owned Temurin 25 runtime
when the machine has none.

## Commands

```text
rl hytale status
rl hytale install [--patchline release|pre-release] [--allow-download] [--force]
rl hytale install --archive PATH
rl hytale install --mirror NAME|auto [--build N] [--allow-download] [--force]
rl hytale mirror add NAME FILE|URL [--allow-download]
rl hytale mirror list
rl hytale mirror check [--mirror NAME] [--patchline BRANCH] [--refresh] --allow-network
rl hytale mirror remove NAME --yes

rl hytale setup --name NAME [--source ID|--game-dir PATH] [--user-data PATH]
                            [--isolated] [--java PATH] [--force]
rl hytale play [INSTANCE] [--profile NAME] [--online] [--account NAME]
                           [--args "..."] [--java PATH] [--allow-launch] [--detach]

rl hytale instance discover
rl hytale instance list
rl hytale instance add NAME [--source ID|--game-dir PATH] [--user-data PATH]
                             [--isolated] [--java PATH]
rl hytale instance show INSTANCE
rl hytale instance use INSTANCE
rl hytale instance remove INSTANCE --yes [--delete-user-data]
rl hytale instance rename INSTANCE NEW_NAME
rl hytale instance note set TEXT [--instance NAME]
rl hytale instance note clear [--instance NAME]
rl hytale instance description set TEXT [--instance NAME]
rl hytale instance description clear [--instance NAME]
rl hytale instance icon set IMAGE [--instance NAME]
rl hytale instance icon clear [--instance NAME]
rl hytale instance move INSTANCE --position N
rl hytale instance env set NAME VALUE [--instance NAME]
rl hytale instance env clear [NAME] [--instance NAME]
rl hytale instance java [INSTANCE] [--java PATH|--auto]
rl hytale instance export INSTANCE --to PATH [--mode build|game|modpack]
                                      [--format zip|json] --allow-write
rl hytale instance import PATH [--name NAME] [--instance EXISTING]
                               --allow-write [--allow-download]

rl hytale java install [--instance NAME] --allow-download

rl hytale profile list
rl hytale profile create NAME [--uuid UUID]
rl hytale profile use PROFILE
rl hytale profile delete PROFILE --yes

rl hytale mods list [INSTANCE] [--query TEXT] [--state all|enabled|disabled]
rl hytale mods add INSTANCE PATH --allow-write
rl hytale mods remove INSTANCE MODS --yes
rl hytale mods search [QUERY] [--source modifold|curseforge] [--page N] [--limit N]
rl hytale mods info PROJECT [--source NAME]
rl hytale mods files PROJECT [--source NAME]
rl hytale mods plan --select SOURCE:PROJECT[@FILE],... [--instance NAME]
rl hytale mods install --select SOURCE:PROJECT[@FILE],... [--instance NAME]
                       --allow-download --yes
rl hytale mods update [--instance NAME] --allow-download --yes
rl hytale mods check [--instance NAME] --allow-network
rl hytale mods enable MODS --yes [--instance NAME]
rl hytale mods disable MODS --yes [--instance NAME]

rl hytale worlds list [INSTANCE]
rl hytale worlds show WORLD [--instance NAME]
rl hytale worlds delete WORLD --yes [--instance NAME]
rl hytale logs list [INSTANCE]
rl hytale logs tail [INSTANCE] [--source ID] [--lines N] [--level LEVEL]
                     [--filter TEXT] [--skip N] [--cursor OFFSET]
rl hytale logs follow [INSTANCE] [--source ID] [--level LEVEL] [--cursor OFFSET]
                        [--interval SECONDS] [--background]
rl hytale import-hyprism
rl hytale doctor

rl content list [--game eco:hytale] [--instance NAME]
rl content search QUERY --game eco:hytale --instance NAME [--source modifold|curseforge]
rl content plan SELECTORS --game eco:hytale --instance NAME
rl content install SELECTORS --game eco:hytale --instance NAME --allow-download --yes
rl content enable ENTRIES --game eco:hytale --instance NAME --yes
rl content disable ENTRIES --game eco:hytale --instance NAME --yes
rl content status --game eco:hytale --instance NAME
rl content diff --game eco:hytale --instance NAME
rl content deploy --game eco:hytale --instance NAME --yes
rl content verify --game eco:hytale --instance NAME
rl content purge --game eco:hytale --instance NAME --yes

rl share targets [--game eco:hytale]
rl share create TARGET --game eco:hytale [--name NAME]
rl share code PROFILE [--out FILE]
rl share preview CODE
rl share import CODE --yes --allow-sources all
rl share rollback PROFILE [--revision N]

rl captures list [--game eco:hytale] [--instance NAME]
rl captures open CAPTURE [--game eco:hytale]
rl captures share CAPTURE --to DIR [--game eco:hytale]
```

The platform `content` commands and the Hytale-specific `mods` commands use the same catalog,
resolver and content lock. `rl content install` is the game-neutral path: it requires `--yes`,
passes `--allow-download` to Hytale's network gate, and returns the exact applied dependency
closure. `rl hytale mods install` remains available for Hytale-specific options and diagnostics.
`rl content enable|disable` resolves the profile's entry ids (`modifold:alpha` or a local file name)
through the same service as `rl hytale mods enable|disable`; `rl content order|sort` refuse because
Hytale has no launcher-owned mod load order.

A shared Hytale profile is one instance's catalog mods: provider project ids, exact pinned file
ids and the enabled set. It carries no mod bytes, saves or worlds, so the receiver downloads the
same pinned files through the existing catalog paths; mods outside the profile and local
file-only mods are left in place. `rl share preview` lists the missing and changing files and every
source prefix before anything downloads, and `rl share import` needs `--yes` plus those prefixes.
Publishing and each applied revision are the platform's own immutable generations.

`install` downloads through the official Hytale downloader protocol: it prints a device URL and
code, waits for approval, verifies the package SHA-256, and extracts atomically into
`$XDG_DATA_HOME/Hytale/install/<patchline>/package/game/latest` (the official layout). It does not
need the official launcher. `--archive` imports an official ZIP already on disk and never touches
the network. Without `--allow-download` the command refuses before any request.

`mirror add` stores a HyPrism-compatible `.mirror.json` from a local file or HTTPS URL. Both
`pattern` (with `FullBuildUrl` and/or `DiffPatchUrl`) and `json-index` sources are accepted.
Pattern discovery supports
`static-list`, `json-api`, `manifest`, `head-probe` and `html-autoindex`; a `json-index` source
uses `ApiUrl`, `RootPath`, `Structure: flat|grouped` and `PlatformMapping`. `install --mirror NAME`
resolves the newest full build (or `--build N`) and installs it. Rook still requires a provider
SHA-256: for a `json-index` source add the Rook extension `JsonIndex.Sha256` as a literal digest or
a URL template. A root `Headers` object is a Rook extension: its string values are sent on the
build download, so a private mirror can require a token without putting it in the URL. Optional
`Priority` (an integer from -1000 to 1000) and `Enabled` (boolean) root fields feed the shared
artifact-source resolver; disabled mirrors are never offered to automatic selection. Both
descriptor forms go through the same resolver, which enforces HTTPS, SHA-256 shape and a stable
priority order. Optional root `SpeedTest` and `Cache` objects map to the same shared artifact
policy: `SpeedTest.PingUrl`, `PingTimeoutSeconds` and `SpeedTestSizeBytes` describe a bounded probe,
while `Cache.IndexTtlMinutes` and `SpeedTestTtlMinutes` set discovery and measurement lifetimes.
`mirror check --allow-network` pings each enabled mirror and samples its resolved build; results are
cached in-process for the descriptor TTL and `--refresh` bypasses them. Probe headers use the same
root `Headers` object. A `.zip` full build uses the normal extraction path; a `.pwr` full build is applied
by Butler into a staging tree first. A descriptor may also publish a differential route through
`DiffPatchUrl` with `{from}`, `{to}` and `{version}` expansion, or through a grouped json-index
`patch` group; a patch-only mirror is usable for an update without publishing a full build. Every
patch chain starts at the installed marker build, is checked by the shared artifact patch policy,
and still passes through Butler, wharf signature verification and the marker journal. Rook never
bundles a mirror.

`install --mirror auto` ranks every enabled mirror by `Priority` (descending) and id, then resolves
and downloads in that order. A source that cannot resolve or verify its download is skipped and the
next one is tried; extraction starts only after a verified archive is chosen, so fallback never
leaves a half-promoted client. `--build N` without `--mirror` also uses this automatic ranking.
Automatic selection never contacts a disabled mirror; naming one explicitly still does.

`play --detach` returns once the OS accepted the client process and prints the durable session id;
`rl session logs <id>` follows the supervised output and `rl session stop <id>` stops it. Without
`--detach`, `play` waits for the client to exit. A pending differential update is reported by
`rl hytale status` and `rl hytale doctor` and is the first suggested next command.

## Official accounts

The host-trusted `accounts.hytale` account-provider component carried by the Hytale package
contributes the `hytale` account provider; the game module requests host-owned launch material
through `IAccountLaunchWorkflow`. Sign-in uses the
official OAuth authorization-code flow with PKCE and a loopback callback; the refresh token stays
in the launcher vault and the account record contains no token.

```text
rl account login hytale
rl account use NAME --for hytale
rl hytale play --online --allow-launch
```

`--account NAME` implies `--online`. Without either flag Play stays offline and uses the selected
offline profile. Each online launch asks the account service for an operation-scoped session lease:
the Hytale provider presents a typed `BrowserUri` challenge, exchanges the account access token for
the identity and session values, the
platform projects both into process-boundary placeholders, and the lease deletes the values after
the client starts. A failed or expired sign-in is reported as a refusal with the next command,
never as a patched client or a local auth server.

## Instance packages

`export` writes one portable package outside the instance's game and user-data trees:

| Mode | Contents |
|---|---|
| `build` | game tree, `UserData/Saves`, `UserData/Mods`, and a mod list |
| `game` | game tree only |
| `modpack` | mods only, for another instance |

`--format zip` writes the files plus `hytale-package.json`; `--format json` writes only the template
manifest and is valid for `build` and `game`. Build and modpack ZIPs also carry
`hytale/content.json`: `import` merges an entry only when its named mod file was imported, so a
package cannot make the lock claim a mod that is not present. `import` extracts into a
launcher-owned staging folder, rejects traversal and links, and never overwrites an existing
instance or mod file. A `.pwr` import runs the normal full-build installer into the official
layout and prints the next `instance add` command; it does not create an instance record itself.
`import-hyprism` registers installed
HyPrism instances and imports its non-official profiles; HyPrism's own files are read only, and
profiles with `IsOfficial: true` are skipped because their tokens are not available.

## Mod catalog and dependencies

`mods search|info|files|plan` are read-only. Modifold works without a key; CurseForge needs the
user's own key in `RL_HYTALE_CURSEFORGE_KEY`. Rook does not scrape, bundle or share a CurseForge key.

`plan` resolves each `SOURCE:PROJECT[@FILE]` selection to an exact compatible file, follows only
required dependency edges, and reports cycles, missing dependencies and conflicting pins instead of
guessing. `install` downloads the whole batch through `Re.GameKit` into a persistent cache, verifies every
SHA-256 the catalog publishes, refuses unsafe file names and unreadable archives, and hands the
complete managed file set to the platform deployment engine. The engine is the only file owner: it
plans, links or copies, backs up anything displaced, verifies the bytes, journals the batch and
recovers an interrupted run before launch. The Hytale content lock is the desired-state metadata
(name, catalog id, enabled flag, dependency ids), not a second file-ownership record. A catalog
file with no
published digest uses the observed-integrity path: the host records the SHA-256 it received and
re-verifies that sidecar before cache reuse; this is corruption evidence, not provider
verification. A failure leaves no partial mod file and no
lock change. `update` moves every managed enabled mod to the newest compatible file as one batch;
local and disabled entries are left alone. `enable` and `disable` rename between `name.jar` and
`name.disabled`, and `remove` refuses a mod another installed mod still requires.

Hytale enables mods per world in its own world settings. This surface manages the files and the
launcher's lock; it never rewrites a world's configuration or invents a global enabled flag.

## Managed updates

The catalog-managed mods of an instance are part of the platform update surface:

```text
rl content update policy eco:hytale --mode on-launch
rl content update list --game eco:hytale --check [--instance NAME]
rl content update apply eco:hytale --instance NAME --yes
```

`--check` runs `HytaleModsService.PlanUpdateAsync`, which names each enabled catalog entry whose
published file is newer; it downloads nothing and writes neither a mod file nor the content lock.
`apply` runs the same selection set through `mods update`, so a report and its apply cannot
disagree. Local entries, disabled entries and game files are outside the surface: the client build
is still an explicit `rl hytale install --force`.

### Client update and repair

The client build is its own platform surface:

```text
rl game update check --game eco:hytale [--instance NAME]
rl game update apply --game eco:hytale [--instance NAME] --yes --allow-download
rl game verify       --game eco:hytale [--instance NAME]
rl game repair       --game eco:hytale [--instance NAME] --yes --allow-download
```

After every successful install or update the launcher writes `rook-client.json` beside the client
tree at `install/<patchline>/package/game/rook-client.json` (a sibling of `latest`, so a promote
swap does not delete it). It records the version, patchline, archive SHA-256 when known, source
(`official`, `mirror` or `archive`), install time and a bounded file baseline: every file's
relative path and size, with SHA-256 for files up to 8 MiB while at most 512 MiB are hashed. A
missing or unreadable marker means "version unknown", never an error.

`update check` compares the marker version with the official manifest or the newest full build of a
stored mirror. The official source needs a downloader session; without one it reports
`game-update.check-failed` and names `rl hytale install --allow-download` instead of guessing.
Versions are compared as the exact strings their source publishes; when a numeric mirror build and
a release label cannot be ordered, the check says so instead of inventing an order. It never claims
a mandatory update: Hytale's launcher does not require one client version.

`rl game versions list --game eco:hytale` lists only what Hytale's own sources expose: the installed
marker version (`Source: installed`), the official latest when a downloader session can resolve it
(`official`), and every full-build version a stored mirror's descriptor discovers (`mirror`). It is
a one-row list when only one source answers; nothing is fabricated from a version string.

`update apply` prefers a differential route from the installed marker build: the official patch
endpoint first, then a stored mirror's `DiffPatchUrl` or grouped json-index `patch` route. When no
usable route exists it reuses the installer with the same patchline and `--force`: it replaces only
the official client tree with the full archive, leaves `UserData` outside the replaced tree, and
records the new marker. `--install-version V` is honoured when the official latest or a stored
mirror lists `V`; otherwise the command refuses with `game-update.version-unsupported`. An archive
already in `downloads/` is reused before any network read, and an interrupted transfer resumes from
its `.part` instead of starting over.

`verify` is read-only and never reaches the network. With a marker it checks every recorded baseline
file for presence, size and, where recorded, SHA-256, and reports `missing`, `mismatch` or
`unreadable` findings (`ChecksKind: files`). Without a marker it only checks presence (client
executable, `Client/Assets` or `Assets.zip`, and `Server/HytaleServer.jar`, `ChecksKind: presence`)
and says in its warnings that no file baseline exists.

`repair` restores only the **recorded** version. It looks for the cached archive for that exact
version under `downloads/`; when the cache is gone but a source still offers that same build, it
downloads the package, verifies its digest against the marker, and restores it. When the source
only offers a newer build it refuses with `game-update.verify-failed`, names both versions and
`rl game update apply --game eco:hytale --install-version <new> --yes --allow-download`, because
repair must not move the install to another build. Every finding it restores is marked repaired.

#### Differential updates

`rl game update apply --game eco:hytale` prefers Hytale's official differential route. The
official patch endpoint is
`https://account-data.hytale.com/patches/{os}/{arch}/{branch}/{fromBuild}`; it returns `.pwr`
files (the [wharf patch format](https://itch.io/docs/wharf/file-formats/patches.html)) applied with
[`butler apply`](https://itch.io/docs/butler/offline.html) over the installed client. The module
uses the access token of the selected Hytale account, so a signed-in user is not prompted for a
device code just to check or patch.

The launcher marker records the numeric official build id (`build`) next to the display version.
On a fresh official install the build is attached only when the patch endpoint publishes the same
display version as the manifest; otherwise the install succeeds with no build and a later update
falls back to the full archive. A numeric archive or mirror version is recorded as a declared build
but is never treated as proof of an official build.

An update is journaled in the marker:

1. The chain is downloaded and size-capped before the first write.
2. The marker records `pendingBuild`/`pendingVersion` while the old `build` and file baseline stay
   authoritative.
3. Each patch is applied in order; after each step the marker records the completed build and a
   fresh file baseline.
4. After the last step the pending fields are cleared and the final build/baseline are recorded.

If the tree does not match the marker baseline (a partial patch, a manual edit or another
launcher replacing the tree), the patch chain is not continued: the update falls back to the full
archive. `rl game verify` reports `ChecksKind: update-pending` for an interrupted marker instead of
hundreds of misleading file findings, and `rl game repair` refuses to restore an old build over a
partially patched tree.

The patch endpoint publishes a wharf `.pwr.sig` next to each patch. The module downloads it with
the patch, parses its container and 64 KiB block hashes (NONE, Brotli or gzip), and verifies the
tree Butler produced before recording the new build. This is a block-integrity signature, not a
publisher public-key signature: it proves the patched tree matches the container the endpoint
published, not who published it. The `.pwr` bytes themselves are still covered by the host's
observed-integrity cache and the post-step file baseline. The `pwrHead` URL is parsed and rejected
unless HTTPS but is not used. An interrupted patch-file download restarts that file; a completed
build is never re-downloaded.
When the official route is unavailable, a stored mirror's differential route is tried from the
same installed baseline before any full build. A patch-only mirror therefore updates an existing
install without publishing a full archive; the marker records the mirror as the source. If no
patch route is usable, an explicit or automatic update installs the full archive and says so in
`Warnings`.

## Data layout

Launcher-owned state lives under `<ProductPaths.Data>/hytale/`:

```text
instances/<instance-id>/UserData/   only for --isolated, custom or imported trees
content/<instance-id>.json          the per-instance catalog content lock
runtime/<version>/                  a managed Temurin 25 runtime
cache/mods/                         content-addressed verified downloads and observed sidecars
incoming/<id>/                      staging for one package import
state.json.bak                      preserved copy of a legacy state file, when one was migrated
```

Instances and offline profiles are individual typed rows (`hytale.instance/<id>`,
`hytale.profile/<id>`) in the launcher's shared product store. One small index row owns the two
selections, the display order, and the normalized name and game-directory uniqueness maps. Editing
one instance therefore rewrites one row and cannot lose another instance's concurrent edit; adding
or renaming an instance reserves its name and directory through one atomic index update, so two
processes cannot both create the same name. Schema 3 migrates the schema-2 index in place and the
former whole document without dropping data. The rows contain names, paths, UUIDs and play time; they contain no tokens or
passwords. The content lock contains catalog ids, file names, enabled state, SHA-256 values and
the catalog owner/release channel, never mod bytes; the deployment lockfile is the file-ownership record. A `state.json`
from an older build is imported once on first use, split into rows and then kept as
`state.json.bak`.

Live sessions and play time come from the platform play ledger rather than a private PID file. The
status and instance payloads expose `running`, `sessionId`, `sessionStartedAt`, `playedSeconds` and
`lastPlayed`. Different instances may run together; a second launch of the same instance is refused
while its session is running.

The game directory is borrowed. Removing an instance removes its record only; `--delete-user-data`
deletes launcher-owned user data and a game tree copied inside the launcher's instance root, and
refuses borrowed data such as the official launcher's folder. Removal is refused while the client
runs for that instance; another instance may keep running. `instance rename` changes only the
display name. `instance note set|clear` and `instance description set|clear` store up to 512
characters without touching game files. `instance icon set` copies a PNG/JPEG/WebP up to 8 MiB into
the launcher-owned instance directory and `instance icon clear` removes it. `instance move
--position N` changes the durable display order. `instance env set|clear` stores launch environment
variables such as a GPU selector; these are applied to the client process, never to a preview or
log. Notes and descriptions survive package export/import; the icon and environment are local to
this launcher.

## Mods, worlds, saves and diagnostics

Hytale reads global client mods from `UserData/Mods` (`.jar`, `.zip` and folder mods with
`manifest.json`). The shared manifest reader keeps `Group`, `Name`, `Version`, `Author`,
`ReleaseType`, required/optional/incompatible/embedded dependencies and `LoadBefore`; every other
top-level field survives as raw JSON instead of being dropped. `mods list` filters by title, id,
file or author and by enabled state; `mods add` copies one local archive after `--allow-write`.
`mods remove MODS --yes` accepts
comma-separated selectors or `all`, resolves every selector before changing anything, and refuses a
mod another installed mod requires. `mods enable|disable` accept the same selectors or `all`.
Disabled files (`<name>.jar.disabled`) stay listed with `Enabled=no` and re-enable to their original
extension. `mods check --allow-network` reports the exact managed files a later `mods update` would
replace without downloading or writing. A catalog update that changes a mod's file name removes the
old name only through the deployment journal; a file the journal does not own is left in place and
reported in the command's warnings instead of being deleted by the adapter.

`rl captures list|open|share --game eco:hytale` reads the client's F12 screenshots. On Linux the
folder is `<instance game directory>/Client/Hytale Screenshots`, so it belongs to that instance. On
Windows the client writes the user-wide `Pictures/Hytale Screenshots` folder; it is declared as one
global capture root with no instance binding and is listed regardless of how many instances exist
or which one is selected. macOS has no documented location, so no root is declared.

`worlds list` reads `UserData/Saves/<world>` newest first and reports its last-write time,
`preview.png` when the game wrote one, and the total size. `worlds show` reads one world;
`worlds delete --yes` permanently removes one save folder and refuses while that instance runs. The
module does not rename a world or rewrite its settings.

The module exposes `UserData/Saves` as a save set, so the platform's `rl saves
list|create|restore|delete` surface can capture and restore worlds without a game-specific archive
format. `rl hytale logs list` names the newest game log, crash report and JVM fatal log;
`rl hytale logs tail` reads a bounded tail and returns parsed `{ text, level }` entries plus
per-level counts for the matching window. `--level` applies a minimum severity (trace, debug, info,
warn, error or fatal), `--filter` matches literal text, `--skip` pages backwards, and `--cursor`
reads only complete lines after a previous `Next cursor`, which supports live polling without
re-reading the window. `rl hytale logs follow` streams new complete lines until Ctrl-C and starts at
the current end unless a cursor is given. Without `--source` it follows the newest source and
switches to a newer log when the game rotates files. With `--background` the stream is hosted by the daemon:
the command returns an operation id, `rl attach <id> --follow` renders the live records, and Ctrl-C
detaches without stopping the daemon child. Every line is redacted for session tokens; the shared
`LogStream` frame carries the level so a daemon attach does not parse a prefix. Diagnostics read
those same sources, redact session material, and report actionable causes: Java mismatch, missing
assets, a missing mod dependency, a rejected online session, heap exhaustion, a graphics driver
fault and an unreadable world. The newest supervised launch output is declared as a
`session-output` source when its captured file still exists, and a failed exit code is reported as
`hytale.launch.failed` even when the output file was already removed.

The ecosystem contributes a byte-exact snapshot scope covering `UserData/Saves` and
`UserData/Mods`; logs, caches and the game tree are excluded. `rl hytale doctor` reports local
evidence only: whether a client and assets exist, the selected instance and profile, whether the
selected game directory and user data exist, the Java major version, whether the game is running,
and every root discovery searched.

## Settings

| Setting | Meaning |
|---|---|
| `RL_HYTALE_ROOT` | One launcher root to search in addition to the platform defaults. |
| `RL_HYTALE_GAME_DIR` | One exact game directory containing `Client/`. |
| `RL_HYTALE_USER_DATA` | One exact `UserData` directory for the named tree. |
| `RL_HYTALE_JAVA` | One exact Java 25 executable for the named tree. |
| `RL_HYTALE_CURSEFORGE_KEY` | The user's CurseForge v1 API key, only for the CurseForge catalog. |

## Packaging

```bash
./scripts/package-module.sh
```

The script publishes the module, strips host-owned assemblies, writes provenance, signs when
`RL_MODULE_SIGNING_KEY` is set and writes the archive under `artifacts/modules/`. Set `RID` (or
pass `--rid`) for another runtime and `--portable`/`RL_MODULE_PORTABLE=1` to omit `--runtime`.
The manifest version drives the assembly version and the archive name; the registry source entry
must declare the same version and package filename. The module is built against module contract 4
and declares `"minHostApi": 4`; packaging an older-contract binary would be refused before load. The
child registry is regenerated by `scripts/build-registry.py` from
`registries/hytale/modules/hytale.json`.

A locally packaged unsigned module loads under permissive trust, and its instance verbs plus the
supervised launch work because the host-owned subject-kind vocabulary stays trusted and permissive
trust admits the unsigned module's contributions. `rl hytale play` always goes through the same
consented, journalled launch workflow; there is no direct-process fallback. Sign the package for a
normal release, and for a local end-to-end run point `RL_MODULE_TRUST_KEY` at the signing key's
public PEM:

```bash
openssl ecparam -name prime256v1 -genkey -noout -out /tmp/hytale-key.pem
openssl ec -in /tmp/hytale-key.pem -pubout -out /tmp/hytale-pub.pem
RL_MODULE_SIGNING_KEY=/tmp/hytale-key.pem ./scripts/package-module.sh
RL_MODULE_TRUST_KEY=/tmp/hytale-pub.pem rl module install \
  artifacts/modules/hytale-1.2.0.tar.gz
```

## Manual live smoke

Run this on a machine with a real Hytale client and account. It is the only path that can turn the
automated Hytale rows into live evidence.

```text
rl hytale status
rl hytale install --allow-download
rl hytale setup --name live
rl account login hytale
rl account use NAME --for hytale
rl content search <query> --game eco:hytale --instance live --source modifold
rl content plan modifold:<project> --game eco:hytale --instance live
rl content install modifold:<project> --game eco:hytale --instance live --allow-download --yes
rl content list --game eco:hytale --instance live
rl hytale play --online --allow-launch
```

Check the output and the instance tree, not only the exit code:

- the install verifies the official package digest and leaves no partial client tree;
- `content install` returns the exact applied closure and `rl hytale mods list` shows the same files;
- the content lock in `UserData` names every managed mod and no downloaded file is missing;
- online launch completes the typed browser challenge and the process receives placeholders, not
  tokens; captured output and logs contain no token value;
- the lease is gone after launch and `rl hytale status` still reads local state without a network
  call.

## Known limits

- The launcher never patches Hytale's client and never runs a local auth server. Online play uses
  only the official account provider and official game-session endpoint; an account without game
  access is refused by Hytale.
- Offline play is unverified against the current client. It passes a local name and UUID and never
  patches the client or runs a local auth server; current clients are reported to require an offline
  token, so the path may refuse. Hermetic tests cover the no-token invocation, the rendered caveat
  and a fake client's offline-token refusal; none of that is live evidence. `FR-0035` tracks the
  contract.
- No public mirror is bundled. HyPrism also ships none: its official source needs an account and
  third-party mirrors are user-added. `mirror add` is the user-controlled equivalent; Rook does
  not vouch for a descriptor or its operator.
- A mirror install still needs a full build or a patch route whose baseline matches the marker
  build. A patch-only mirror is usable for updates; a fresh install from it needs a `<patchline>`
  full build. `json-index` full builds are supported only when they publish a digest through the
  Rook `JsonIndex.Sha256` extension.
- A build without `Pattern.Sha256` or `JsonIndex.Sha256` is refused rather than installed
  unverified. The default download client follows redirects but refuses to leave an official
  Hytale host, refuses a patch-plan response whose final URI left that host, and drops caller
  credential headers when a mirror redirects to a different host. An injected download
  `HttpClient` keeps its own redirect policy.
- The CurseForge catalog needs the user's own API key. Modifold needs no key.
- Catalog dependency resolution follows required edges published by the catalog. Hytale
  `manifest.json` dependencies are checked against the installed set, but a local archive with an
  unknown dependency must be paired with that dependency by hand.
- Hytale enables mods per world by design; the global `.disabled` rename is a launcher convenience,
  not a game setting.
- Official differential updates need a selected Hytale account with game access and a marker that
  records the numeric installed build; a stored mirror's differential route can be used without
  that account when the marker still records the baseline. An imported tree or a marker without a
  build falls back to the full archive. Patch `.pwr.sig` wharf block signatures are verified; a
  publisher public-key signature is not published, so none is claimed. See **Differential
  updates**. `rl hytale install --force` remains the full-reinstall route. Nothing updates
  automatically.
- A Hytale client is a native process that launches Java internally. The module supervises the
  native process, not the inner JVM, and reports its exit code.

## References

- Official Hytale support, install and log locations:
  <https://support.hytale.com/hc/en-us/articles/45305997507739-How-to-Download-and-Play-Hytale>,
  <https://support.hytale.com/hc/en-us/articles/45315447521947-How-to-Find-Your-Hytale-Logs>
- Official game layout and Java 25 requirement:
  <https://support.hytale.com/hc/en-us/articles/45326769420827-Hytale-Server-Manual>
- HyPrism, the reference offline/custom-auth launcher:
  <https://github.com/hyprismteam/HyPrism>
- hrs-launcher, a minimal MIT launcher with the same stock-client offline invocation:
  <https://github.com/RustedBytes/hrs-launcher>
- Hytale mods folder locations:
  <https://blog.curseforge.com/where-is-the-hytale-mods-folder/>
- Modifold catalog:
  <https://modifold.com/>
- CurseForge Hytale catalog:
  <https://www.curseforge.com/hytale>
