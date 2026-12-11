# Hytale, offline and official

This module installs the stock Hytale client without the official launcher, adds a separate
`rl hytale` surface, and can start the same client either offline or with an official Hytale
account. It never patches `HytaleClient` and never runs a local authentication server.

- **Offline play** passes a local name and UUID through the client's own `--auth-mode offline`.
  This is unverified against current client builds; some builds require an offline token. Official
  servers and account-bound services reject the identity. For local testing without an account, see
  the separate unofficial [`hytale-offline`](../../unofficial/hytale-offline/README.md) module.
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
rl hytale install --mirror NAME [--build N] [--allow-download] [--force]
rl hytale mirror add NAME FILE|URL [--allow-download]
rl hytale mirror list
rl hytale mirror remove NAME --yes

rl hytale setup --name NAME [--source ID|--game-dir PATH] [--user-data PATH]
                            [--isolated] [--java PATH] [--force]
rl hytale play [INSTANCE] [--profile NAME] [--online] [--account NAME]
                           [--args "..."] [--java PATH] [--allow-launch]

rl hytale instance discover
rl hytale instance list
rl hytale instance add NAME [--source ID|--game-dir PATH] [--user-data PATH]
                             [--isolated] [--java PATH]
rl hytale instance show INSTANCE
rl hytale instance use INSTANCE
rl hytale instance remove INSTANCE --yes [--delete-user-data]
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

rl hytale mods list [INSTANCE]
rl hytale mods add INSTANCE PATH --allow-write
rl hytale mods remove INSTANCE FILE --yes
rl hytale mods search [QUERY] [--source modifold|curseforge] [--page N] [--limit N]
rl hytale mods info PROJECT [--source NAME]
rl hytale mods files PROJECT [--source NAME]
rl hytale mods plan --select SOURCE:PROJECT[@FILE],... [--instance NAME]
rl hytale mods install --select SOURCE:PROJECT[@FILE],... [--instance NAME]
                       --allow-download --yes
rl hytale mods update [--instance NAME] --allow-download --yes
rl hytale mods enable MOD --yes [--instance NAME]
rl hytale mods disable MOD --yes [--instance NAME]

rl hytale worlds list [INSTANCE]
rl hytale import-hyprism
rl hytale doctor

rl content list [--game eco:hytale] [--instance NAME]
rl content search QUERY --game eco:hytale --instance NAME [--source modifold|curseforge]
rl content plan SELECTORS --game eco:hytale --instance NAME
rl content install SELECTORS --game eco:hytale --instance NAME --allow-download --yes
rl content status --game eco:hytale --instance NAME
rl content diff --game eco:hytale --instance NAME
rl content deploy --game eco:hytale --instance NAME --yes
rl content verify --game eco:hytale --instance NAME
rl content purge --game eco:hytale --instance NAME --yes
```

The platform `content` commands and the Hytale-specific `mods` commands use the same catalog,
resolver and content lock. `rl content install` is the game-neutral path: it requires `--yes`,
passes `--allow-download` to Hytale's network gate, and returns the exact applied dependency
closure. `rl hytale mods install` remains available for Hytale-specific options and diagnostics.

`install` downloads through the official Hytale downloader protocol: it prints a device URL and
code, waits for approval, verifies the package SHA-256, and extracts atomically into
`$XDG_DATA_HOME/Hytale/install/<patchline>/package/game/latest` (the official layout). It does not
need the official launcher. `--archive` imports an official ZIP already on disk and never touches
the network. Without `--allow-download` the command refuses before any request.

`mirror add` stores a HyPrism-compatible `.mirror.json` from a local file or HTTPS URL. The
descriptor must use a `pattern` source with a `FullBuildUrl`; the supported discovery methods are
`static-list`, `json-api`, `manifest`, `head-probe` and `html-autoindex`. `install --mirror NAME`
resolves the newest full build (or `--build N`) and installs it. A `.zip` full build uses the normal
extraction path; a `.pwr` full build is applied by Butler into a staging tree first. Rook never
bundles a mirror, and it does not follow a patch chain: use a mirror that publishes a full build.

## Official accounts

The module contributes the `hytale` account provider. Sign-in uses the official OAuth
authorization-code flow with PKCE and a loopback callback; the refresh token stays in the launcher
vault and the account record contains no token.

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
instance or mod file. A `.pwr` import
runs the normal full-build installer and registers the result. `import-hyprism` registers installed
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

`update apply` reuses the installer with the same patchline and `--force`: it replaces only the
official client tree with the full archive, leaves `UserData` outside the replaced tree, and records
the new marker. `--install-version V` is honoured when the official latest or a stored mirror lists
`V`; otherwise the command refuses with `game-update.version-unsupported`. An archive already in
`downloads/` is reused before any network read, and an interrupted transfer resumes from its
`.part` instead of starting over.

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

The module does **not** implement Hytale's differential update transport. The official patch
endpoint is `https://account-data.hytale.com/patches/{os}/{arch}/{branch}/{fromBuild}`; it returns
signed `.pwr` files (the [wharf patch format](https://itch.io/docs/wharf/file-formats/patches.html))
applied with [`butler apply`](https://itch.io/docs/butler/offline.html) over the installed build.
That needs the installed client's numeric official build id, which the launcher marker and the
official manifest this module reads do not publish — the marker records the display version such as
`2026.12.04-test`. `fromBuild = 0` is a patch from the empty container, i.e. another full build.
HyPrism's implementation is the reference:
[`PatchManager.ApplyDifferentialUpdateAsync`](https://github.com/hyprismteam/HyPrism/blob/9e498871/Sources/Hyprism.Core/Game/Download/PatchManager.cs)
and [`HytaleVersionSource`](https://github.com/hyprismteam/HyPrism/blob/9e498871/Sources/Hyprism.Core/Game/Sources/HytaleVersionSource.cs).
Rook therefore installs a full archive and every update result states this in `Warnings`
(`HytaleClientUpdate.DifferentialNotImplemented`).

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

Instances, offline profiles and both selections are stored as one typed document in the
launcher's shared product store, so two command processes cannot lose each other's writes. The
document contains names, paths, UUIDs and play time; it contains no tokens or passwords. The
content lock contains catalog ids, file names, enabled state and SHA-256 values, never mod bytes;
the deployment lockfile is the file-ownership record. A `state.json`
from an older build is imported once on first use and then kept as `state.json.bak`.

The game directory is borrowed. Removing an instance removes its record only; `--delete-user-data`
deletes launcher-owned user data and refuses borrowed data such as the official launcher's folder.

## Mods, worlds, saves and diagnostics

Hytale reads global client mods from `UserData/Mods` (`.jar`, `.zip` and folder mods with
`manifest.json`). The module reads the manifest's `Group`, `Name`, `Version` and dependency keys.
`mods add` copies one local archive after `--allow-write`; `mods remove` deletes one exact file after
`--yes`.

`worlds list` reads `UserData/Saves/<world>` and reports its last-write time, `preview.png` when the
game wrote one, and the total size. It does not rename, delete or rewrite a save.

The module exposes `UserData/Saves` as a save set, so the platform's `rl saves
list|create|restore|delete` surface can capture and restore worlds without a game-specific archive
format. Diagnostics read the newest client log and crash report under `UserData`, redact session
material, and report actionable causes: Java mismatch, missing assets, a missing mod dependency, a
rejected online session, heap exhaustion, a graphics driver fault and an unreadable world.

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
must declare the same version and package filename. The module is built against module contract 3
and declares `"minHostApi": 3`; packaging an older-contract binary would be refused before load. The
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
  token, so the path may refuse. `FR-0035` tracks the contract.
- No public mirror is bundled. HyPrism also ships none: its official source needs an account and
  third-party mirrors are user-added. `mirror add` is the user-controlled equivalent; Rook does
  not vouch for a descriptor or its operator.
- Mirror installation supports a full build only. Differential patch chains and `json-index`
  descriptors are rejected rather than guessed; custom request `Headers` are not applied yet.
- A build without `Pattern.Sha256` is refused rather than installed unverified.
- The CurseForge catalog needs the user's own API key. Modifold needs no key.
- Catalog dependency resolution follows required edges published by the catalog. Hytale
  `manifest.json` dependencies are checked against the installed set, but a local archive with an
  unknown dependency must be paired with that dependency by hand.
- Hytale enables mods per world by design; the global `.disabled` rename is a launcher convenience,
  not a game setting.
- The client is never patched differentially. `rl game update apply --game eco:hytale` replaces
  the official tree with a full archive; the official `.pwr` endpoint needs the installed numeric
  build id the marker does not record (see **Differential updates**). An explicit
  `rl hytale install --force` and the official launcher remain equivalent routes. Nothing updates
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
