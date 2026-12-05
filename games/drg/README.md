# Deep Rock Galactic, Steam-owned with an external mod loader

This module adds a first-class `rl drg` surface for Deep Rock Galactic (Steam app `548430`).
Steam owns installation, updates and the process; Rook owns named mod profiles and builds one
external `FSD/Content/Paks/mods_P.pak` that the game mounts on the next launch. It is the
launcher-side replacement for the in-game mod.io flow, not a mod.io client: direct `.pak` files,
`.zip` archives and direct HTTP(S) URLs are supported, while mod.io catalogue links are refused.

The game has no native Linux build. On Linux Steam runs it through Proton, so Steam handoff is the
only launch path Rook uses.

The status page uses a 32×32 sprite sampled from the supplied golden dwarf emblem for
Deep Rock Galactic by Ghost Ship Games.

## What the loader does

- Reads the game's current `FSD-WindowsNoEditor.pak` and the active profile.
- Copies non-conflicting assets from the enabled mod paks. The first profile entry wins a path
  conflict, and the base game's patched assets always win over a mod copy.
- Merges each mod's `AssetRegistry.bin` into the game registry, de-duplicates names, and rewrites
  the registry in the format the cooked game uses.
- Applies the cooked-asset edits the external integration needs:
  - inject the `MI_SpawnMods` actor spawn into `BP_PlayerControllerBase.ReceiveBeginPlay`;
  - replace the `FSDIsModdedServer` / `FSDIsModdedSandboxServer` calls with `false`;
  - hide the built-in modding tab and redirect its widget;
  - patch the server-list entry's modded check, target platform and rebuilt tooltip imports.
- Rewrites Kismet jump offsets and ubergraph entry points after those edits. This is required:
  UAssetAPI serializes the new expression sizes, but UE4 does not recalculate those targets.
- Adds Mint's cooked integration assets (`MI_SpawnMods`, `BPL_MINT`, JSON and UI widgets) and a
  Mint-postcard-compatible `meta` blob.
- Installs Mint's proxy hook (`x3daudio1_7.dll`) next to the game executable. The hook advertises
  mods in the server list, applies the Steam checks and provides the native functions the cooked
  assets call.
- Writes `Rook/integration.json` so a later `rl drg status` can identify the pak, its profile and
  whether it is stale.
- Builds the pak before touching the game directory, then commits the pak and hook as one file set.
  If the commit fails, both previous files are restored.

The hook is the native counterpart of the asset patches; without it the integration assets show
`MINT HOOK FAILED TO LOAD`. Rook installs the hook it ships, leaves an identical copy alone, and
replaces a different copy only with `--force`. `mods uninstall` removes Rook's integration pak and
Rook's bundled hook; a hook whose bytes do not match Rook's is reported and left in place.

## Commands

```text
rl drg status
rl drg install --allow-launch
rl drg play [--allow-launch] [--args "..."] 

rl drg mods add <source...> [--name NAME] [--allow-network] [--allow-write]
rl drg mods install <source...> [--name NAME] [--allow-network] [--allow-write]
rl drg mods list
rl drg mods enable <names|all>
rl drg mods disable <names|all>
rl drg mods remove <names|all> --yes
rl drg mods order <names...>
rl drg mods update <names|all> [--allow-network] [--allow-write]
rl drg mods apply [--allow-write] [--force]
rl drg mods uninstall [--yes] [--force]

rl drg profiles list
rl drg profiles create <name>
rl drg profiles use <name> --yes
rl drg profiles delete <name> --yes
```

`--allow-write` gates every launcher-library or game-pak write. `--allow-network` gates downloads.
`--allow-launch` gates the Steam install/launch handoff. `--force` is required to replace a
`mods_P.pak` that Rook did not build.

## Launch and profile rules

- `mods apply` refuses while a DRG process is visible. It builds into the launcher build directory,
  then commits `mods_P.pak` and the bundled hook together; a failed build or commit never leaves
  only one of them changed.
- `play` asks Steam to launch the game. When a Rook integration is installed it adds
  `-disablemodding` so the in-game mod manager does not fight the external pak. Rook never edits
  Steam's launch options or saves.
- A foreign or stale `mods_P.pak` is refused. A stale pak is one built for another profile, a
  different enabled-mod set, or a different game build (the Steam build id and main pak identity are
  part of the integration digest); rebuild with `rl drg mods apply --allow-write`.
- `profiles use` only changes the active profile. The installed pak stays in place and is reported
  stale until the next apply.
- `mods uninstall` removes the Rook integration pak and Rook's bundled hook. It does not remove the
  library, profiles, a foreign Mint DLL or game files. The storage boundary declares the launcher
  root and two game subtrees (`FSD/Content/Paks`, `FSD/Binaries/Win64`) writable; the main pak, the
  game executable and `FSD/Saved` are sealed.

## Sources and limits

- Supported sources: a standalone `.pak`, a `.zip` containing a `.pak`, or a direct HTTP(S) URL to
  either. Downloads are size-capped at 2 GiB.
- mod.io catalogue pages, workshop URLs and other account-gated listings are not resolved. Supply
  the actual pak/zip file instead.
- `FSD/Mods` is not used. DRG's local-folder loader is a development path that forces sandbox mode;
  the external pak is the production path.
- The loader does not download mods automatically, does not run a background update loop and does
  not modify the game's `FSD/Saved` tree.
- Mods that depend on the built-in mod.io UI are outside this integration; the external loader and
  the bundled Mint hook do not use a mod.io account.

## Layout

Launcher state (per user):

```text
<launcher-data>/drg/
  active-profile
  profiles/<name>/profile.json
  library/<sha256>.pak
  build/<profile>-<digest>.pak
  cache/
```

Game state:

```text
<Steam>/steamapps/common/Deep Rock Galactic/
  FSD/Content/Paks/FSD-WindowsNoEditor.pak   # game-owned
  FSD/Content/Paks/mods_P.pak                # Rook-owned integration output
  FSD/Binaries/Win64/x3daudio1_7.dll         # Rook's bundled Mint hook (or a foreign copy)
```

Steam discovery follows `RELIB_STEAM_ROOT` / `RL_STEAM_ROOT` and the normal Steam libraries. The
module only reads the app manifest and the install; it does not patch Steam or the game executable.

## Verification

The unit suites cover pak inspection, the content-addressed library, profiles, registry merging and
the bytecode offset remapper. For the reference `OptionsAudioFix_P` profile, the ten patched assets
and `FSD/AssetRegistry.bin` are byte-identical to Mint's output; the only intentional pak
differences are Rook's marker entry and the `meta` blob.

The rebuilt pak and the bundled hook have passed a live launch: `rl drg play --allow-launch`
started the game with `-disablemodding`, `mods_P.pak` was held open, and
`FSD/Binaries/Win64/mint_hook.log` contains `hook initialized` with no pattern-resolution errors.
No new crash directory appeared, and the MINT menu no longer shows the hook-failure blocker.
