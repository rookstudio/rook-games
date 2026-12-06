# Hytale, offline-first

This module can install the stock Hytale client without the official launcher, using the same
official downloader device-code flow, then adds a separate `rl hytale` surface around it: named
instances, stable offline identities, local mods, world listing and a supervised offline launch.
It never patches `HytaleClient`, runs a local authentication server or reads Hytale's account store.
An install still needs a Hytale account with game access, or a user-added mirror. Rook bundles no
mirror; you choose and trust the source yourself.

The offline mode is the stock client's own launch mode:

```text
HytaleClient --app-dir <game> --user-dir <UserData> --java-exec <java25>
             --auth-mode offline --uuid <uuid> --name <name>
```

Single-player and LAN play work. Official servers and account-bound services reject an offline
identity; the module reports that instead of pretending otherwise.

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
before a launch starts.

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
rl hytale play [INSTANCE] [--profile NAME] [--args "..."] [--java PATH] [--allow-launch]

rl hytale instance discover
rl hytale instance list
rl hytale instance add NAME [--source ID|--game-dir PATH] [--user-data PATH]
                             [--isolated] [--java PATH]
rl hytale instance show INSTANCE
rl hytale instance use INSTANCE
rl hytale instance remove INSTANCE --yes [--delete-user-data]
rl hytale instance java [INSTANCE] [--java PATH|--auto]

rl hytale profile list
rl hytale profile create NAME [--uuid UUID]
rl hytale profile use PROFILE
rl hytale profile delete PROFILE --yes

rl hytale mods list [INSTANCE]
rl hytale mods add INSTANCE PATH --allow-write
rl hytale mods remove INSTANCE FILE --yes
rl hytale worlds list [INSTANCE]
rl hytale import-hyprism
rl hytale doctor
```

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

A minimal descriptor the user can write or receive from a mirror operator:

```json
{
  "SchemaVersion": 1,
  "Id": "community",
  "Name": "Community",
  "SourceType": "pattern",
  "Pattern": {
    "BaseUrl": "https://mirror.example/hytale",
    "FullBuildUrl": "{base}/{os}/{arch}/{branch}/0_to_{version}.pwr",
    "Sha256": "{version}.pwr.sha256",
    "VersionDiscovery": {
      "Method": "static-list",
      "StaticVersions": [ 72, 71 ]
    }
  }
}
```

`{os}` is `linux`, `windows` or `darwin`; `{arch}` is `amd64` or `arm64`; `{branch}` is the
requested patchline. `OsMapping`, `ArchMapping` and `BranchMapping` adapt a mirror that uses other
names. `Sha256` is required for install and may use the same placeholders as `FullBuildUrl`; it is
the expected lowercase SHA-256 of the full build. The descriptor is stored verbatim, so `mirror
add` works offline once the file is local.

`play` is a preview unless `--allow-launch` is given. A real launch goes through the platform's
consented, journalled process supervisor and waits for the client to exit; elapsed time is recorded
on the instance. The launcher refuses a second client while a `HytaleClient` process is visible.

`setup` registers the preferred installed tree as the `default` instance and creates the named
offline profile. It is idempotent: an existing instance over the same game directory is selected
instead of duplicated.

`instance add --isolated` (and `setup --isolated`) creates launcher-owned `UserData` instead of
borrowing the install's data. Without `--isolated`, the instance uses the tree's existing
`UserData`, so the official launcher's worlds remain visible.

`import-hyprism` registers every installed HyPrism instance and imports its non-official profiles.
HyPrism's own files are read only; profiles with `IsOfficial: true` are deliberately skipped
because their tokens are not available and an offline identity with their name would be
misleading.

## Data layout

Launcher-owned state lives under `<ProductPaths.Data>/hytale/`:

```text
instances/<instance-id>/UserData/   only for --isolated or custom trees
state.json.bak                      preserved copy of a legacy state file, when one was migrated
```

Instances, offline profiles and both selections are stored as one typed document in the
launcher's shared product store, so two command processes cannot lose each other's writes. The
document contains names, paths, UUIDs and play time; it contains no tokens or passwords. A
`state.json` from an older build is imported once on first use and then kept as `state.json.bak`.

The game directory is borrowed. Removing an instance removes its record only; `--delete-user-data`
deletes launcher-owned user data and refuses borrowed data such as the official launcher's folder.

## Mods and worlds

Hytale reads global client mods from `UserData/Mods` (`.jar`, `.zip` and folder mods with
`manifest.json`). The module reads the manifest's `Group`, `Name`, `Version` and dependency keys.
`mods add` copies one local archive after `--allow-write`; `mods remove` deletes one exact file after
`--yes`. Hytale enables mods per world in its own world settings, so this module never invents a
global enabled/disabled flag and never edits a world's configuration.

`worlds list` reads `UserData/Saves/<world>` and its last-write time. It does not rename, delete or
rewrite a save.

## Diagnostics and snapshots

`rl hytale doctor` reports local evidence only: whether a client and assets exist, the selected
instance and profile, whether the selected game directory and user data exist, the Java major
version, whether the game is running, and every root discovery searched. It does not start the
game or write state.

The ecosystem contributes a byte-exact snapshot scope covering `UserData/Saves` and
`UserData/Mods`; logs, caches and the game tree are excluded.

## Settings

| Setting | Meaning |
|---|---|
| `RL_HYTALE_ROOT` | One launcher root to search in addition to the platform defaults. |
| `RL_HYTALE_GAME_DIR` | One exact game directory containing `Client/`. |
| `RL_HYTALE_USER_DATA` | One exact `UserData` directory for the named tree. |
| `RL_HYTALE_JAVA` | One exact Java 25 executable for the named tree. |

## Packaging

```bash
./scripts/package-module.sh
```

The script publishes the module, strips host-owned assemblies, writes provenance, signs when
`RL_MODULE_SIGNING_KEY` is set and writes the archive under `artifacts/modules/`. Set `RID` (or
pass `--rid`) for another runtime and `--portable`/`RL_MODULE_PORTABLE=1` to omit `--runtime`.
The manifest version drives the assembly version and the archive name; the registry source entry
must declare the same version and package filename. The module is built against module contract 2
and declares `"minHostApi": 2`; packaging a contract-1 binary would be refused before load. The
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
  artifacts/modules/hytale-1.0.0.tar.gz
```

## Known limits

- Offline only. Online Hytale authentication is not implemented; there is no OAuth flow, token
  store or official game-session projection.
- Installation is an explicit `rl hytale install`. It does not implement differential patching or
  background updates; rerun the install with `--force` to replace a build, or use the official
  launcher. A Hytale account with game access is required for the download.
- No public mirror is bundled. HyPrism also ships none: its official source needs an account and
  third-party mirrors are user-added. `mirror add` is the user-controlled equivalent; Rook does
  not vouch for a descriptor or its operator.
- Mirror installation supports a full build only. Differential patch chains and `json-index`
  descriptors are rejected rather than guessed; custom request `Headers` are not applied yet.
- A build without `Pattern.Sha256` is refused rather than installed unverified.
- No mod catalog or dependency resolver. Download a mod with the normal tooling, then
  `rl hytale mods add`.
- Mods are enabled per world by Hytale itself; this surface only manages the files.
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
