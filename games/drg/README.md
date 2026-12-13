# Deep Rock Galactic, Steam-owned with an external mod loader

This module adds a first-class `rl drg` surface for Deep Rock Galactic (Steam app `548430`).
Steam owns installation, updates and the process; Rook owns named mod profiles and builds one
external `FSD/Content/Paks/mods_P.pak` that the game mounts on the next launch. Mods come from a
local `.pak`, a `.zip` containing one, a direct HTTP(S) URL, or a DRG mod.io catalogue link such as
`https://mod.io/g/drg/m/russian-dub-for-mcdwarves`. A mod.io link resolves through the public web
API the mod.io site uses, so no account or token is needed, and the mod's declared dependencies are
added with it.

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
- Builds the pak before touching the game directory, then hands the generated pak and hook to the
  platform deployment engine. The engine journals the write, backs up a displaced file, verifies
  the bytes and recovers an interrupted run before launch; its lockfile is the file-ownership
  record while `profile.json` remains intent. A build artifact is reused for the same profile
  digest, so the reviewed plan and the apply cannot disagree because the marker embedded a new
  timestamp.

The hook is the native counterpart of the asset patches; without it Mint's integration UI shows a
slide-in titled `MINT HOOK FAILED` / `MINT WILL NOT FUNCTION CORRECTLY` (the body text says
`The MINT hook was not sucessfully installed.`). Rook installs the hook it ships, leaves an
identical copy alone, and replaces a different copy only with `--force`. `mods uninstall` removes
Rook's integration pak and Rook's bundled hook; a hook whose bytes do not match Rook's is reported
and left in place. A hook failure is scoped to the build that produced it: `play` refuses a foreign
hook and a log failure recorded after the installed hook, but resets a failure older than the
installed hook through the deployment engine before launching, so one bad attempt cannot brick
`play` forever. The reset is a generated empty `mint_hook.log`; the engine backs up the old log in
its deployment backup area, and the next native attempt appends a fresh result.

## Commands

```text
rl drg status
rl drg doctor
rl drg install --allow-launch
rl drg play [--allow-launch] [--args "..."] [--allow-write]

rl drg mods add <source...> [--name NAME] [--allow-network] [--allow-write]
rl drg mods install <source...> [--name NAME] [--allow-network] [--allow-write]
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
rl drg mods apply [--allow-write] [--force]
rl drg mods backups
rl drg mods rollback [--to ID] --allow-write
rl drg mods uninstall [--yes] [--force]

rl drg profiles list
rl drg profiles create <name>
rl drg profiles clone <source> <target>
rl drg profiles use <name> --yes
rl drg profiles delete <name> --yes
```

`--allow-write` gates every launcher-library or game-pak write. `--allow-network` gates downloads.
`--allow-launch` gates the Steam install/launch handoff. `--force` is required to replace a
`mods_P.pak` that Rook did not build.

## Manager beyond Mint

- A real profile health pass: `mods lint` reports path conflicts with the winner and losers,
  case-only path collisions, lone `.uasset`/`.uexp` halves, shader bytecode, non-asset files,
  outdated pak versions, empty paks, assets that the base game overrides, and duplicate content.
  `--deep` hashes library files and compares mod assets with the game pak.
- `mods verify` checks every library blob against its recorded SHA-256 without network or writes.
- `mods gc` deletes library paks that no profile references and prunes stale mod.io cache entries;
  `--dry-run` lists them. A profile that cannot be read aborts the pass rather than risking a
  referenced blob.
- `mods outdated` compares every mod.io-backed entry with the catalogue without downloading the
  file; `mods update` skips the download when the published file id is unchanged.
- `mods backups` / `mods rollback` retain the last five Rook-built `mods_P.pak` files and restore one
  with the bundled hook, atomically. A bad update is reversible without rebuilding.
- `doctor` checks Steam discovery, the install, the main pak, shared-depot owners, the active
  profile, pak readability, integration freshness, hook identity, the hook log, Steam's own
  launch-option string, and whether the game is running. The same findings are exposed to the
  launcher-wide `rl doctor`.
- `status` includes the profile audit, conflicts, hook-log state, Steam launch-option state, DLC app
  ids and shared-depot count. DLC ids are local `dlcappid` evidence; cosmetic DLC has no local
  content folder to reconcile. A failed hook is visible before launch rather than as the in-game
  MINT slide-in.
- `mods list` and `profiles list` are rich tables; additions are validated before any library blob is
  written, and every profile mutation is serialized by a launcher-root lock.
- Profile cloning, multi-line URL lists, and `play --allow-write` (rebuild a stale profile
  immediately before handing off to Steam) remove the common multi-step workflows.

Rook never writes Steam's launch options. A game started directly from Steam therefore does not get
Rook's `-disablemodding` argument; `doctor` and `status` call that out. Launch through
`rl drg play --allow-launch` for the integrated path. If Steam's own launch options already contain
`-disablemodding`, direct Steam launches get the same disabled built-in modding UI.

## Launch and profile rules

- `mods apply` refuses while a DRG process is visible. It audits the profile, builds into the
  launcher build directory, then applies the generated pak and hook through the deployment engine,
  which backs up displaced bytes and rolls back a failed batch. The game process is checked before
  the build. `content status/diff/deploy/verify/purge` expose the same plan and ownership record.
- `play` calls the platform's composed launch gate (content-update policy plus deployment
  recovery) before the handoff, so the module and the launcher-wide rule agree on what may launch.
  A blocked gate refuses with the gate's reason and next command; a recovery or policy warning is
  reported with the launch. When no composed gate is registered, `play` recovers an interrupted
  deployment itself.
- `play` asks Steam to launch the game. When a Rook integration is installed it adds
  `-disablemodding` so the in-game mod manager does not fight the external pak. Rook never edits
  Steam's launch options or saves. `play --allow-write` rebuilds a stale pak before the handoff;
  without it a stale pak is refused with the exact command to run.
- `mods install` never downloads and then fails because the game is running: the sources are added
  to the profile and library, and the result says the rebuild is pending. Close the game, then run
  `rl drg play --allow-launch --allow-write` so the pak is rebuilt before the next launch;
  `rl drg mods apply --allow-write` remains the standalone rebuild.
- `play` refuses a foreign hook, a missing hook, or a hook log whose failure is newer than the
  installed hook. A failure older than the installed hook is reset before launch, as described
  above. A current failure points at `FSD/Binaries/Win64/mint_hook.log` instead of repeating the
  same build.
- `content install` honours each selection's enabled flag: a selected disabled entry is installed
  disabled, and an existing disabled entry that is selected is enabled (together with the
  dependencies the request enabled). Entries another enabled mod still needs stay enabled. The
  result reports `Applied` only when the effective profile matches the resolved plan; a mismatch is
  a warning and no next command.
- A foreign or stale `mods_P.pak` is refused. A stale pak is one built for another profile, a
  different enabled-mod set, or a different game build (the Steam build id and main pak identity are
  part of the integration digest); rebuild with `rl drg mods apply --allow-write`.
- With zero enabled mods and a pak still installed, the next action is
  `rl drg mods uninstall --yes`, not an impossible apply.
- `profiles use` only changes the active profile. The installed pak stays in place and is reported
  stale until the next apply. Switching back to the profile the pak was built for does not warn.
- A malformed profile is rejected as data, not allowed to crash status; a hand-edited SHA cannot
  escape the content-addressed library.
- `mods uninstall` removes the Rook integration pak and Rook's bundled hook. It does not remove the
  library, profiles, a foreign Mint DLL or game files. The storage boundary declares the launcher
  root and two game subtrees (`FSD/Content/Paks`, `FSD/Binaries/Win64`) writable; the main pak, the
  game executable and `FSD/Saved` are sealed.

## Sources and limits

- Supported sources: a standalone `.pak`, a `.zip` containing a `.pak`, a direct HTTP(S) URL to
  either, or a DRG mod.io catalogue link. Downloads are size-capped at 2 GiB.
- A mod.io link (`https://mod.io/g/drg/m/<slug>`, optionally pinned with `#<mod id>/<file id>`)
  resolves through the same public web API the mod.io site uses; no account or token is needed.
  The latest published file is used unless the link pins one, and the mod's declared dependencies
  are added in the same command. Titles are folded to a profile-safe name (for example
  `Russian Dub for MC/Dwarves` becomes `Russian Dub for MC Dwarves`).
- Each mod.io entry records its mod id, file id, file version and dependency mod ids. Adding the
  same mod.io mod twice is refused, an already-present dependency is skipped by mod id, and a
  dependency whose preferred name is taken by a local entry is installed as `<name> (mod.io)` so
  lint can still match it. Enabling a mod enables its recorded dependency chain; `mods lint` warns
  when a dependency is missing or disabled.
- A downloaded mod.io archive is checked against the file's published MD5 before it is unpacked.
  Catalogue requests retry a rate-limited or failed response with `Retry-After` and backoff.
- A mod.io file already present in the content-addressed library is reused from a per-file cache,
  so removing and re-adding the same pinned mod does not download it again.
- Set `RL_MODIO_TOKEN` to a mod.io OAuth token to use the official `api.mod.io` path, which can
  reach files the anonymous catalogue hides. Without it the public web catalogue is used. A
  rejected token reports a clear error, and unsetting it restores the public path.
- Other mod.io games, workshop URLs and other account-gated listings are not resolved. Supply the
  actual pak/zip file instead.
- `FSD/Mods` is not used. DRG's local-folder loader is a development path that forces sandbox mode;
  the external pak is the production path.
- The loader downloads a mod only when a command asks for it, does not run a background update loop
  and does not modify the game's `FSD/Saved` tree.
- Mods that depend on the built-in mod.io UI are outside this integration; the external loader and
  the bundled Mint hook do not use a mod.io account. A mod.io dependency that is only a UI hub is
  installed like any other pak.

## Managed updates

A profile's mod.io-backed entries are part of the platform update surface:

```text
rl content update policy eco:drg --mode on-launch
rl content update list --game eco:drg --check
rl content update apply eco:drg --yes
```

`--check` compares every recorded mod.io file id with the catalogue and downloads no content.
`apply` refreshes those entries and then rebuilds `mods_P.pak`, so a reported update is mounted on
the next launch instead of only sitting in the library. Both act on the profile named by the
instance (or the active profile when none is named); a non-active profile is refreshed in place and
the result says the active profile's pak is unchanged, so an update check or apply cannot silently
report on a different profile. Steam still owns the game binary; a direct Steam launch keeps
Steam's own update.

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
  FSD/Content/Paks/mods_P.pak                # Rook-owned integration output
  FSD/Binaries/Win64/x3daudio1_7.dll         # Rook's bundled Mint hook (or a foreign copy)
```

Steam discovery follows `RELIB_STEAM_ROOT` / `RL_STEAM_ROOT` and the normal Steam libraries. The
module only reads the app manifest and the install; it does not patch Steam or the game executable.

## Verification

The module suite runs the shipping parser, dispatcher and module registration against a temp
launcher root and a fake Steam library:

```bash
dotnet test tests/Re.Module.Drg.Tests
```

The ecosystem suite covers pak inspection, the content-addressed library, profiles, profile
locking, malformed-profile refusal, registry merging, the bytecode offset remapper, the lint set,
hook-log health, backups/rollback and the doctor:

```bash
dotnet test tests/Re.Eco.Drg.Tests
```

An opt-in live contract check resolves a known mod against the real mod.io API and follows its
signed download URL:

```bash
RL_DRG_LIVE=1 dotnet test tests/Re.Eco.Drg.Tests --filter LiveModIoContract
```

For the reference `OptionsAudioFix_P` profile, the ten
patched assets and `FSD/AssetRegistry.bin` are byte-identical to Mint's output; the only intentional
pak differences are Rook's marker entry and the `meta` blob.

The rebuilt pak and the bundled hook have passed a live launch: `rl drg play --allow-launch`
started the game with `-disablemodding`, `mods_P.pak` was held open, and
`FSD/Binaries/Win64/mint_hook.log` contains `hook initialized` with no pattern-resolution errors.
No new crash directory appeared, and the MINT menu no longer shows the hook-failure blocker.
`rl drg doctor` is the pre-launch check for that path; it reports the exact hook-log line instead
of leaving the in-game slide-in as the first symptom.
