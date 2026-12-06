# Valheim

Valheim is a Steam game with a native Linux build, a Windows build and a macOS bundle. This module
discovers the Steam app (`892970`), launches it, installs the BepInEx loader and manages
Thunderstore packages in named profiles. Steam owns installation, updates and authentication;
the launcher owns loader and mod files.

The design deliberately avoids the r2modman friction that makes modding Valheim feel like a second
job:

- **No separate manager application.** The same `rl` command that launches the game searches,
  installs and updates packages.
- **No profile ceremony.** A profile named `default` is created and activated on first run.
  Profiles are there for people who want separate mod sets, not a required first step.
- **No browser round trip.** `rl valheim mods install Jotunn` resolves dependencies and downloads
  the package in one command.
- **No "install loader, then install mods" dance.** The first package install automatically
  installs the current BepInEx loader pack when it is missing.
- **No manual link or copy step when switching profiles.** One command repoints the game's BepInEx
  content directories at the chosen profile; packages are not reinstalled.

## Requirements

- **Steam and the Valheim app.** Valheim is supported only through Steam. The module does not
  install or repair game files; use Steam for that. Ownership is never inferred from local files;
  a Steam refusal is authoritative.
- **The game must be closed** for loader installation, profile activation and package removal.
  Writes while Valheim runs are refused.
- **Thunderstore is public.** No account, token or API key is used. Network access is always
  explicit through `--allow-network`.

## Steam discovery

The module asks `Re.Steam` for app `892970`. A deployment can point discovery at a specific Steam
root with `RL_STEAM_ROOT` or `RELIB_STEAM_ROOT`; otherwise the normal Linux, Windows and macOS
roots are searched. Status works when Steam or the game is absent: it reports what was searched and
what to do next instead of throwing.

The game data directory is IronGate's per-user directory:

| Platform | Location |
|---|---|
| Linux | `$XDG_CONFIG_HOME/unity3d/IronGate/Valheim` (default `~/.config/...`) |
| Windows | `%USERPROFILE%\AppData\LocalLow\IronGate\Valheim` |
| macOS | `~/Library/Application Support/unity.IronGate.Valheim` |

Launcher-owned state lives under `<ProductPaths.Data>/valheim/`:

```
loader.json                  recorded loader files and SHA-256 hashes
active-profile               the active profile name
profiles/<name>/profile.json packages, enabled state and owned files
profiles/<name>/BepInEx/     plugins, config, patchers, monomod
backups/                     files preserved during an adopted merge
```

## BepInEx loader

The loader pack is Thunderstore's `denikson/BepInExPack_Valheim` (the deprecated
`BepInEx/BepInExPack_Valheim` name is accepted and treated as the same singleton loader). The pack
zip has a `BepInExPack_Valheim/` wrapper; the wrapper is stripped and root README/icon/manifest
documentation is skipped.

Installation records every written file with its SHA-256 in `loader.json`. A later removal deletes
only files whose bytes still match that record; files changed after installation are kept and
reported. Installation is idempotent: asking for the version that is already installed writes
nothing.

Loader files that arrive as a dependency of an ordinary mod never go to `BepInEx/plugins`. The
loader is a singleton: if it is already installed, a package that pins an old pack version does not
downgrade it. If it is absent, the latest pack is installed, not the pinned old version. Updating
the loader is always an explicit `loader install`.

```bash
rl valheim loader install --allow-network --allow-write
rl valheim loader install --allow-network --allow-write --force
rl valheim loader remove --yes
```

`loader install` refuses when the game directory already contains BepInEx files this launcher did
not install; `--force` takes ownership. `loader remove` refuses while the game runs.

## Thunderstore client

The client uses only public, unauthenticated endpoints:

- Search: `https://thunderstore.io/api/cyberstorm/listing/valheim/?ordering=last-updated&page=N&q=...`
- Latest package: `https://thunderstore.io/api/experimental/package/{namespace}/{name}/`
- Exact version: `https://thunderstore.io/api/experimental/package/{namespace}/{name}/{version}/`

Every request sends a `User-Agent`. A missing package, HTTP 429 and transport failures become typed
errors with actionable messages. JSON readers ignore unknown fields so a Thunderstore addition does
not break a launcher release. Tests inject `HttpClient` and never use the live network.

## Package specifications

`mods install`, `mods update`, `mods enable`, `mods disable` and `mods remove` accept one or more
comma-separated values:

| Form | Example |
|---|---|
| Namespace/Name | `ValheimModding/Jotunn` |
| Namespace/Name@version | `ValheimModding/Jotunn@2.30.3` |
| Namespace-Name | `ValheimModding-Jotunn` |
| Full name with version | `ValheimModding-Jotunn-2.30.3` |
| Unique search name | `Jotunn` |

A bare search name is resolved against Thunderstore. If more than one result is plausible, the
command refuses and lists the candidate full names rather than guessing. Path traversal and
separators are rejected before a package name touches the filesystem.

## Profiles

A profile is a complete BepInEx content tree. Activating one links four paths inside the game
install at the profile:

```
<game>/BepInEx/plugins   -> <data>/valheim/profiles/<name>/BepInEx/plugins
<game>/BepInEx/config    -> <data>/valheim/profiles/<name>/BepInEx/config
<game>/BepInEx/patchers  -> <data>/valheim/profiles/<name>/BepInEx/patchers
<game>/BepInEx/monomod   -> <data>/valheim/profiles/<name>/BepInEx/monomod
```

Linux and macOS use symbolic links. Windows uses a directory junction created as
`cmd /c mklink /J` with an argument list. The loader's own `BepInEx/core` and doorstop files stay in
the game directory; only mod content moves between profiles.

On a fresh game the loader pack may already have written an empty `plugins` directory or
`config/BepInEx.cfg`. Those loader-owned files are merged into the active profile automatically;
the `--adopt` flag is only needed for content this launcher did not install. An adopted file that
clashes with a profile file is preserved under `backups/`; nothing unmanaged is deleted.

Switching profiles never reinstalls packages. Deleting a profile never touches the game directory
and is refused while that profile is active.

```bash
rl valheim profiles list
rl valheim profiles create testing
rl valheim profiles use testing --yes
rl valheim profiles use testing --yes --adopt
rl valheim profiles delete testing --yes
rl valheim profiles export default ./valheim-profile.json --yes
rl valheim profiles import ./valheim-profile.json --name testing
rl valheim profiles import ./valheim-profile.json --name testing --overwrite
```

A profile export is a JSON document listing packages, versions, dependencies and owned files. An
import writes the document but does not download packages; install the listed packages on the
target machine or copy the profile directory.

## Mods

`mods install` resolves each package to the latest or requested version, walks exact dependency
versions recursively, and installs into the active profile. Dependencies that name the loader are
recorded as a minimum requirement only; they never appear as ordinary profile packages and never
cause plugin/file conflicts.

Package zips are mapped as follows:

| Archive path | Profile path |
|---|---|
| `plugins/x` or `BepInEx/plugins/x` | `BepInEx/plugins/<namespace>-<name>/x` |
| root `x.dll` | `BepInEx/plugins/<namespace>-<name>/x.dll` |
| `patchers/x` | `BepInEx/patchers/x` |
| `monomod/x` | `BepInEx/monomod/x` |
| `config/x` | `BepInEx/config/x` |
| README, changelog, icon, manifest | skipped |

Root-level DLLs (for example `BepInEx_ConfigurationManager`) land in the package's plugin
directory. Legacy `BepInEx/plugins` prefixes are accepted. Two packages that write the same relative
file are refused with both package names before anything is written.

Enabling and disabling changes only `profile.json`. Disabling a package with enabled dependents is
refused unless `--force`, which disables those dependents too and reports them. Removal deletes
only files the package owns and whose SHA-256 still matches; changed files are kept. Enabled
dependents are refused unless `--force`.

```bash
rl valheim mods search Jotunn
rl valheim mods search Jotunn --limit 5
rl valheim mods install Jotunn --allow-network --allow-write
rl valheim mods install ValheimModding/Jotunn@2.30.3 --allow-network --allow-write
rl valheim mods install Jotunn,BepInEx_ConfigurationManager --allow-network --allow-write
rl valheim mods list
rl valheim mods list --all
rl valheim mods enable Jotunn
rl valheim mods disable Jotunn
rl valheim mods disable Jotunn --force
rl valheim mods remove Jotunn --yes
rl valheim mods remove Jotunn --yes --force
rl valheim mods outdated --allow-network
rl valheim mods update all --allow-network --allow-write
rl valheim mods update Jotunn --allow-network --allow-write
```

`mods install` is the one-command path from a clean install to modded: it bootstraps the loader
when needed and reports that loader action in the result. `mods outdated` compares installed and
latest versions; `mods update all` updates every outdated package and preserves the dependency
closure.

## Launch

The default launch is direct, not through Steam:

- With BepInEx installed, it starts `start_game_bepinex.sh <game-dir>` on Linux/macOS. On Windows it
  starts `valheim.exe` with the loader's `winhttp.dll` beside it.
- Without BepInEx, vanilla direct launch starts the native executable.
- `SteamAppId` and `SteamGameId` are set to `892970` for both direct paths so Steam authentication
  and the Steam overlay behave normally.

`--via-steam` asks the running Steam client to launch app `892970` through its normal app launch.
The launcher never edits Steam launch options. If you want BepInEx to load through a Steam launch,
configure `./start_game_bepinex.sh %command%` in Steam yourself; this launcher only documents it.

```bash
rl valheim play
rl valheim play --allow-launch
rl valheim play --allow-launch --args "-console"
rl valheim play --via-steam --allow-launch
```

`play` is a preview without `--allow-launch`. It refuses while Valheim already runs and when the
game or executable is absent. A launch preview names the exact command and environment.

## Status

`rl valheim status` is a compact fetch page with Steam, Valheim and Mods sections, plus exactly one
actionable next command. Machine output (`--json`) carries the flat fields and a typed `ValheimStatus`
payload; the presentation view is never serialized.

The game status (`eco:valheim`, registered with `AddGame`) reports:

- `HasMods = true`, `ManagesInstall = false`, `ManagesLaunch = true`
- `ContributesInstances = false`, `UsesAccounts = false`
- install state and evidence from the Steam manifest
- steps for Steam, game, loader and profile
- a single next command

## Safety and limits

- Steam configuration, launch options and the game installation are never edited.
- Loader and package extraction rejects absolute paths, `..` traversal and symbolic links; writes
  are atomic; loader removal and package removal verify recorded SHA-256 hashes.
- Valheim must be stopped for loader installation, profile activation and package removal.
- The module does not manage dedicated servers.
- r2modman profile codes/import URLs are not supported; use the JSON profile export/import.
- Thunderstore authentication, publishing, ratings and comments are out of scope.
- Package version selection is exact or latest; prerelease and semver range solving is not
  implemented beyond Thunderstore's own version strings.
- Mod configuration files are installed but not edited by the launcher.
- Steam ownership cannot be proven locally; a Steam refusal remains authoritative.

## Verification

The module suite runs the shipping parser, dispatcher, module registration and share adapter
against a temporary Steam root, a fake Thunderstore transport and a scripted process table:

```bash
dotnet test tests/Re.Module.Valheim.Tests
```

The ecosystem suite covers profile documents, BepInEx projection, dependency resolution,
reconciliation and exact-version selection. The repository gate runs both plus every other module
suite:

```bash
dotnet test tests/Re.Eco.Valheim.Tests
./gate.sh
```
