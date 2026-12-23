# Deep Rock Galactic

Steam-owned Deep Rock Galactic (app `548430`) with named Rook mod profiles and a local mod
library. Steam owns installation, updates and the process; on Linux Steam runs the Windows build
through Proton, so the Steam handoff is the only launch path.

The official package manages intent, the mod library and the profile pak. It builds and installs
`mods_P.pak` from the enabled profile mods without touching the base game pak. It does **not** patch
cooked game assets, does not install a proxy DLL or a game emblem, and does not alter Steam launch
options. The package carries one required host-trusted component, `drg-codec`, for pak building.
An optional integration provider such as Mint is a separate independently installed package; it
contributes through the public `drg/integration@2` point and is neither referenced by DRG source
nor shipped inside the `drg` package.

## What it does

- Discovers the Steam install and reads `FSD-WindowsNoEditor.pak`.
- Builds one `mods_P.pak` from the enabled profile entries and the game's current registry, then
  installs it atomically.
- Stores named profiles, a content-addressed mod library, backups and a profile audit.
- Adds mods from an explicit `--file` local path (a standalone `.pak` or a `.zip` containing one,
  host-staged through `ISelectedFileAccess` in guest placement), a direct HTTP(S) URL, or a DRG
  mod.io catalogue link. A mod.io link resolves through the public web API and pulls its declared
  dependencies.
- Verifies library blobs, lints path conflicts and pak metadata, lists outdated mod.io entries, and
  removes unreferenced library files.
- Hands install, verify and launch to Steam. The base game and Steam launch options stay untouched.

## Commands

```text
rl drg status
rl drg doctor
rl drg install --allow-launch
rl drg play [--allow-launch] [--args "..."] [--allow-write]

rl drg mods add --file ./MyMod.pak [--name NAME] [--allow-write]
rl drg mods add <url...> [--name NAME] [--allow-network] [--allow-write]
rl drg mods install --file ./MyMod.pak [--name NAME] [--allow-write]
rl drg mods install <url...> [--name NAME] [--allow-network] [--allow-write]
rl drg mods apply [--allow-write] [--force]
rl drg mods uninstall [--yes] [--force]
rl drg mods list
rl drg mods lint [--deep] [--base]
rl drg mods verify
rl drg mods gc [--dry-run] [--allow-write --yes]
rl drg mods enable <names|all>
rl drg mods disable <names|all>
rl drg mods remove <names|all> --yes
rl drg mods order <names...>
rl drg mods update <names|all> [--allow-network] [--allow-write]
rl drg mods outdated [--allow-network]
rl drg mods backups
rl drg profiles list
rl drg profiles create <name>
rl drg profiles clone <source> <target>
rl drg profiles use <name> --yes
rl drg profiles delete <name> --yes
```

`--allow-write` gates every launcher-library or game-file write. `--allow-network` gates
downloads. `--allow-launch` gates the Steam handoff.

## Profile health

- `mods lint` reports path conflicts with the winner and losers, case-only collisions, lone
  `.uasset`/`.uexp` halves, shader bytecode, non-asset files, outdated pak versions, empty paks,
  assets the base game overrides, and duplicate content. `--deep` hashes library files and compares
  mod assets with the game pak.
- `mods verify` checks every library blob against its recorded SHA-256 without network or writes.
- `mods gc` deletes library paks that no profile references and prunes stale mod.io cache entries.
- `mods outdated` compares mod.io-backed entries with the catalogue without downloading; `mods
  update` skips the download when the published file id is unchanged.
- `mods backups` retains Rook-built integration backups; a restore is atomic.
- `doctor` checks Steam discovery, the install, the main pak, shared-depot owners, the active
  profile, pak readability, Steam's launch-option string and whether the game is running. The same
  findings reach `rl doctor`.
- `status` includes the profile audit, conflicts, DLC app ids and the shared-depot count.

Rook never writes Steam's launch options. A game started directly from Steam uses Steam's own
arguments; the official module does not alter them.

## Sources and limits

- Supported sources: a local `.pak` or `.zip` containing one passed with `--file` (host-staged
  through `ISelectedFileAccess` in guest placement; raw local paths in `sources` are rejected when
  that seam is present), a direct HTTP(S) URL to either, or a DRG mod.io catalogue link. Downloads
  are size-capped at 2 GiB.
- A mod.io link (`https://mod.io/g/drg/m/<slug>`, optionally pinned with `#<mod id>/<file id>`)
  resolves through the same public web API the mod.io site uses; no account or token is needed.
- A mod.io entry records its mod id, file id, file version and dependency mod ids. Duplicates are
  refused, dependencies are added or enabled together, and `mods lint` reports a missing or
  disabled dependency.
- Other mod.io games, Workshop URLs and account-gated listings are not resolved. Supply the actual
  pak or zip with `--file` instead.
- `FSD/Mods` is not used. The module does not run a background update loop and does not modify
  `FSD/Saved`.

## Guest placement

The game module ships signed `sandbox.grants.json` and runs as a guest under the default
`official-guest` policy. Set explicit roots for guest use: `RL_DRG_DIR` for the game install and
`RELIB_STEAM_ROOT`/`RL_STEAM_ROOT` for Steam discovery; Steam launches/installs use the declared
`drg-steam` (store-app) and `steam-uri` handoff launchables. Guest mod.io access is limited to the
declared public origins; local mod files are passed with `--file` and host-staged through
`ISelectedFileAccess` into module staging (raw local paths in `sources` are rejected when that seam
is present), arbitrary third-party URLs fail closed, and state/cache grants are 1 GiB each.

The `drg` package declares only its required `drg-codec` pak codec as a host-trusted component
in `components.json` (no grants). DRG reaches it through `drg/pak-codec@1`, exchanging on-disk
files through `ExtensionOperationScope`. `force-guest` refuses/skips host-trusted components, so
pak operations fail closed there while the main guest module still loads. `drg-mint` is not a
component, module reference or registry entry of `drg`: when its independent package is installed,
it contributes to `drg/integration@2` without modifying DRG source and follows the host placement
policy for its own package identity.

## Managed updates

A profile's mod.io-backed entries are part of the platform update surface:

```text
rl content update policy eco:drg --mode on-launch
rl content update list --game eco:drg --check
rl content update apply eco:drg --yes
```

`--check` compares recorded mod.io file ids with the catalogue and downloads nothing. `apply`
refreshes those entries and then asks the same deployment seam to apply the profile. Both act on
the profile named by the instance (or the active profile when none is named); a non-active profile
is refreshed in place and the result says the active profile is unchanged.

## Layout

Launcher state (per user):

```text
<launcher-data>/drg/
  active-profile
  profiles/<name>/profile.json
  library/<sha256>.pak
  build/<profile>-<digest>.pak
  backups/<id>.pak
  backups/<id>.json
  cache/
  profiles.lock
```

Game state:

```text
<Steam>/steamapps/common/Deep Rock Galactic/
  FSD/Content/Paks/FSD-WindowsNoEditor.pak   # game-owned
  FSD/Content/Paks/mods_P.pak                # Rook-built profile output
  FSD/Binaries/Win64/x3daudio1_7.dll         # external runtime file, if one is present
```

The module writes only its own `mods_P.pak` and backups. It does not patch Steam, the base pak or
the game executable.

## Verification

The module suite runs the shipping parser, dispatcher and module registration against a temp
launcher root and a fake Steam library:

```bash
dotnet test tests/Re.Module.Drg.Tests
```

The ecosystem suite covers pak inspection, the content-addressed library, profiles, profile
locking, malformed-profile refusal, registry merging, the lint set, backups and the doctor:

```bash
dotnet test tests/Re.Eco.Drg.Tests
```

An opt-in live contract check resolves a known mod against the real mod.io API and follows its
signed download URL:

```bash
RL_DRG_LIVE=1 dotnet test tests/Re.Eco.Drg.Tests --filter LiveModIoContract
```
