# RimWorld

RimWorld is a first-class game module without a store requirement. A GOG or manually unpacked
install is enough; Steam is used only when a Steam library already contains app `294100`. The
launcher never downloads RimWorld itself.

The module targets RimWorld 1.6 and 1.7 (the Waylith engine). Everything on this page comes from
`src/Re.Eco.RimWorld` (paths, XML, sorting, rules, profiles, imports, launch) and
`modules/Re.Module.RimWorld` (commands, game status, status art).

## First run

Point the launcher at the install that owns `Data/Core`:

```bash
rl rimworld setup --game-dir "$HOME/GOG Games/RimWorld"
rl rimworld status
```

If RimWorld keeps its configuration somewhere non-standard, name that directory too:

```bash
rl rimworld setup \
  --game-dir "$HOME/GOG Games/RimWorld" \
  --config-dir "$HOME/.config/unity3d/Ludeon Studios/RimWorld by Ludeon Studios"
```

`--clear` removes the explicit overrides and falls back to deployment settings and known paths:

```bash
rl rimworld setup --clear
```

### Discovery order

The game directory is resolved in this order, and the first candidate with a content directory
wins:

1. The explicit override saved by `rl rimworld setup`.
2. `RL_RIMWORLD_DIR`.
3. Known direct-install / GOG paths:
   - Linux: `~/GOG Games/RimWorld`, `~/Games/RimWorld`, `~/rimworld`, `~/RimWorld`,
     `~/.local/share/RimWorld`, `~/GOG/Games/RimWorld`, and their nested `game` directories.
   - Windows: GOG Galaxy games, `GOG Games`, `Program Files/RimWorld`, and Steam
     `common/RimWorld`.
   - macOS: `~/Applications/RimWorld.app`, `/Applications/RimWorld.app`, GOG installs, and their
     nested `game` directories.
4. Steam app `294100`, only when a discovered library already has its manifest.

A content directory is the directory containing `Data` plus `Version.txt`, `Data/Version.txt` or
`Data/Core`. That makes a nested GOG `game` folder, a macOS `.app` with content in
`Contents/Resources`, and a split bundle layout work without a manual copy. `ContentDir` and
`BundleDir` are recorded separately from the selected path, and the executable and Mods folder are
resolved from them.

The configuration root is:

- Linux: `$XDG_CONFIG_HOME` (or `~/.config`)/`unity3d/Ludeon Studios/RimWorld by Ludeon Studios`.
- Windows: `%USERPROFILE%/AppData/LocalLow/Ludeon Studios/RimWorld by Ludeon Studios`, or the
  1.7 `.../Ludeon Studios/RimWorld` candidate when that root already holds `Config/ModsConfig.xml`.
- macOS: `~/Library/Application Support/RimWorld`.

`RL_RIMWORLD_CONFIG` overrides it, and `rl rimworld setup --config-dir` overrides both.

The game version is read from `Version.txt` or `Data/Version.txt`; for example `1.7.5028 rev1`
reports major/minor `1.7`. Mod compatibility uses that major/minor pair.

## Commands

```bash
rl rimworld status
```

Shows the game directory, version, install source, configuration file, mod counts, applied sorting
rules, recorded Workshop updates and whether the game is running. This is the shared fetch-style
status page, not a wall of facts.

It also reconciles the official `Data/<Dlc>` folders with the DLC app ids Steam records in app
294100's `InstalledDepots` (the `dlcappid` field). `status` reports each expansion separately and
warns when Steam records a DLC whose content folder is missing, or when another DLC is installed
but the Steam manifest does not record it. A GOG or direct install has no Steam app id and reports
the folders without inventing a mismatch. These are local manifest and directory facts, not an
entitlement check.

The module also registers a read-only `doctor` probe. It reports a missing install, missing
`ModsConfig.xml`, DLC manifest/content mismatches, recorded Workshop items whose content is gone,
load-order errors and Workshop updates. It never walks Workshop item bytes, starts Steam or writes
`ModsConfig.xml`; run `rl rimworld mods verify` for the explicit size check.

### Diagnostics

The module exposes the platform diagnostic surface for the one install:

```bash
rl diagnose --game eco:rimworld --instance install
rl diagnose --game eco:rimworld --instance install --source log --strict
```

It declares only the `Player.log` files that exist. RimWorld 1.6 and older use Unity's player log:
`<config>/Player.log` on Windows and Linux, and Unity's
`~/Library/Logs/Ludeon Studios/RimWorld by Ludeon Studios/Player.log` on macOS. The 1.7 Waylith
build writes `<config>/Logs/Player.log`; the launcher prefers the newest existing file and never
declares a path it did not find. `Player-prev.log` is offered as the previous session. The tail is
byte- and line-bounded, user paths and Steam ids are redacted, and every finding carries a stable
code: `rimworld.mod.load-exception` (with the mod namespace), `rimworld.mod.missing-dependency`,
`rimworld.mod.duplicate-package-id`, `rimworld.mod.unsupported-version`,
`rimworld.mod.invalid-metadata`, `rimworld.xml.load-failure`, `rimworld.memory.out-of-memory` and
`rimworld.gpu.initialize-failed`. A finding never launches the game or writes a file.

```bash
rl rimworld setup [--game-dir PATH] [--config-dir PATH] [--clear]
```

Persists explicit locations in `<launcher data>/rimworld/settings.json`. A game directory that does
not resolve to a content directory is refused.

```bash
rl rimworld play
rl rimworld play --allow-launch
rl rimworld play --allow-launch --sort
rl rimworld play --allow-launch --steam
rl rimworld play --allow-launch --args "-quicktest"
```

The first form previews the exact native program and arguments. `--sort` applies a clean load
order before the game starts; a cycle or missing dependency refuses the launch and writes nothing.
The executable order is `RimWorld.exe`, `RimWorldWin64.exe`, `RimWorldWin.exe` on Windows,
`RimWorld`, `RimWorldLinux`, `RimWorld.x86_64`, `RimWorldLinux.x86_64` on Linux, and
`Contents/MacOS/RimWorld` or `RimWorldMac` inside a bundle on macOS. `--steam` hands a Steam-owned
install to the Steam client even when a native executable exists; Steam is also the fallback when
the install came from Steam and has no runnable executable. A running game is never launched twice.

### Saves

RimWorld exposes one local save set named `local` through the platform save capability. The roots
are the resolved configuration directory's `Saves`, `Config` and `Scenarios`; the publisher-managed
`Mods` folder is deliberately excluded. Capture and restore use the shared content-addressed
engine, so `rl saves list --game eco:rimworld` and `rl saves create --game eco:rimworld --instance
local` work without a game-specific backup command. A restore is confirmed with `--yes` and takes a
safety snapshot first.

### Captures

RimWorld declares `<resolved config>/Screenshots` as a local capture root, exposed through the same
`ICaptureSource` seam as every other game. The platform lists, opens and copies captures without
decoding them:

```bash
rl captures list --game eco:rimworld
rl captures open CAPTURE_ID --path
rl captures share CAPTURE_ID --to DIR
```

### Mods

```bash
rl rimworld mods list
rl rimworld mods list --all
rl rimworld mods search harmony
rl rimworld mods search core --limit 5
rl rimworld mods enable brrainz.harmony,author.mod
rl rimworld mods disable author.mod
```

`mods list` shows the active set by default. `--all` includes inactive mods. Package ids are
matched case-insensitively, but the mod's canonical spelling is what gets written into
`ModsConfig.xml`. Enabling and disabling are reversible and write immediately; the game must be
closed.

Enabling a mod also enables every installed dependency it declares, transitively, and reports each
one. A dependency is satisfied by its primary `packageId` or any 1.6 `alternativePackageIds` entry.
A dependency that is not installed stays a warning with a `steamWorkshopUrl` install command when
the mod declared one. Disabling a package that another active mod still requires is reported as a
broken dependency.

```bash
rl rimworld mods deps
rl rimworld mods deps --all
```

Reports missing, inactive and satisfied dependencies, the mods that require each one, and
`rl rimworld mods install <id>` when the dependency's `About.xml` declared a Workshop link.
`--all` also inspects inactive mods.

```bash
rl rimworld mods sort
rl rimworld mods sort --apply
rl rimworld mods sort --apply --force
```

Preview is the default and never writes. `--apply` writes only `activeMods`; `--force` permits a
write when a cycle or missing dependency was found. Every write is atomic, is preceded by a
timestamped backup in `<launcher data>/rimworld/backups`, and is refused while RimWorld runs.

### Sorting rules

- Official packages are pinned in canonical order: Core, Royalty, Ideology, Biotech, Anomaly,
  Odyssey. Any additional folder under `Data` with an `About/About.xml` is discovered too, so a
  future expansion does not need a launcher release.
- `brrainz.harmony` and `zetrith.prepatcher` are pinned before ordinary mods when present.
- `modDependencies` and `loadAfter`/`forceLoadAfter` put the named mod before the dependent mod.
  `alternativePackageIds` satisfy a dependency, and `steamWorkshopUrl` gives a person or command a
  direct install path.
- `loadBefore`/`forceLoadBefore` put the current mod before the named target.
- `*ByVersion` lists (`modDependenciesByVersion`, `loadAfterByVersion`, `loadBeforeByVersion`,
  `incompatibleWithByVersion`, and the forced forms) override the base list for the exact
  `v1.6`/`v1.7` entry.
- `authors` lists, `url` and `description` are read from `About.xml`; older comma-separated
  `author` text still works.
- Community and user rules add `loadAfter`, `loadBefore`, `forceLoadAfter`, `forceLoadBefore`,
  `incompatibleWith`, `loadTop`, `loadBottom` and `isFramework`. A `loadBottom` rule may be
  overridden by a hard dependency; that conflict is reported instead of hidden.
- Alphabetical package id is the deterministic tie-break.
- The sorter reports cycles (including their members), missing active dependencies, incompatible
  active pairs, unsupported game versions, duplicate package ids, active ids that are not installed,
  unused framework mods, tier rules that a hard edge overrode, and dangling `loadAfter`/`loadBefore`
  targets. A soft dangling target is a warning; a dangling `forceLoadAfter`/`forceLoadBefore` edge
  blocks an ordinary write until it is enabled or removed. The content plan maps these findings onto
  the neutral conflict kinds (`missing-master`, `missing-reference`, `duplicate`, `cycle`,
  `incompatible`, `missing`, `other`) through the validated conflict-kind map while a soft dangling
  warning stays a warning. The same entry set is exposed through the module's content-sort provider
  so the platform planner computes the same deterministic order.
  Status reports `Load order: needs sort` and points at `rl rimworld mods sort --apply` until the
  active list matches the computed order.

A mod's `LoadFolders.xml` is read against the running version and active ids. An active mod with no
`v1.6`/`v1.7` entry, or with a listed folder that does not exist, is reported as a warning; it does
not block a write.

### Community and user rules

Rules use the RimPy/RimSort Community Rules Database JSON shape. Put files in
`<launcher data>/rimworld/rules/` (`communityRules.json` and `userRules.json`); every `*.json` file
there is loaded, and user entries add edges without losing community entries.

```bash
rl rimworld rules list
rl rimworld rules list --all
rl rimworld rules import ./communityRules.json --yes
rl rimworld rules import ./userRules.json --user --yes
rl rimworld rules import ./userRules.json --user --overwrite --yes
```

`rules list` shows rules for installed mods by default. `rules import` validates the JSON before
writing, refuses an existing target without `--overwrite`, and writes the exact source bytes through
the same journal every other launcher-owned RimWorld file uses. A malformed rule file is reported by
status and validation and the other files still load.

```bash
rl rimworld mods validate
```

Read-only report of every diagnostic above, with counts for duplicates, missing dependencies,
cycles, incompatibilities, unsupported versions, applied rules and load-folder issues.

```bash
rl rimworld mods import ./MyMod --yes
rl rimworld mods import ./MyMod.zip --yes
rl rimworld mods import ./MyMod.zip --name MyMod --yes
```

Copies a directory or extracts a `.zip` into `<content>/Mods`. One wrapper directory is allowed; the
single folder containing `About/About.xml` becomes the mod. An existing target is never
overwritten. Archive entries with absolute paths, `..`, or symbolic links are rejected, so a zip
cannot escape the Mods folder. `--yes` is required. Profile and mod names also reject Windows
reserved device names (`CON`, `NUL`, `COM1`, ...), trailing dots and trailing spaces.

### Workshop

```bash
rl rimworld mods install 2557224146 --allow-launch
rl rimworld mods install https://steamcommunity.com/sharedfiles/filedetails/?id=2557224146 --enable --allow-launch
rl rimworld mods install https://steamcommunity.com/sharedfiles/filedetails/?id=COLLECTION --deps --allow-launch
rl rimworld mods outdated
rl rimworld mods outdated --online
rl rimworld mods update --allow-launch
rl rimworld mods update --online --allow-launch
rl rimworld mods verify
```

`install` resolves the item's published metadata from Valve's public file endpoint — no account and
no API key — and expands a Workshop collection through the public collection endpoint into its
member items. It asks the running Steam client to download the result, waits for a settled
`About.xml`, and records which package id the item became in
`<launcher data>/rimworld/workshop.json` through the same journaled writer every other
launcher-owned RimWorld file uses. Steam owns the content: the launcher does not create a
subscription, does not download from a third-party host, and does not write a game file. Valve
does not document the client's `+workshop_download_item` command; it is an explicit, opt-in
convenience, Steam may change it, and Steam will not auto-update the result. The local read-only
`outdated` check remains available without it. `--enable`
adds the resulting package ids to the active set after the download settles, including installed
dependencies, and refuses while RimWorld runs. `--deps` follows every dependency a downloaded mod
declares with a `steamWorkshopUrl`, recursively and depth-bounded; a missing dependency without a
Workshop link is reported instead of guessed.

`outdated` compares every Workshop item this launcher recorded with the publication stamp Steam
stores beside the downloaded copy. `--online` checks every installed Workshop mod (recorded or not)
against Valve's published metadata and reports a newer remote `time_updated`; if the endpoint or
Steam is unavailable it returns the local answer with a warning instead of failing. `update`
re-downloads only the items with a changed stamp and rewrites the record; `update --online` uses the
same all-installed check. Text search of the Workshop needs a Steam Web API key and is deliberately
not offered; an id, a collection id or a Steam Community link is the supported input.

`verify` walks every Workshop item Steam recorded for app `294100` and compares its bytes with the
`size` in `appworkshop_294100.acf`. It reports `complete`, `incomplete`, `extra`, `missing` or
`unknown`. This is a size check, not a hash: an interrupted download or a missing directory is
visible, a same-size change is not. It is read-only and never downloads, repairs or deletes
Workshop content. The walk is explicit, so `status` does not pay for it.

The same surface answers the platform command:

```bash
rl content update policy eco:rimworld --mode on-launch
rl content update list --game eco:rimworld --check
rl content update apply eco:rimworld --yes
```

### Profiles

```bash
rl rimworld profiles list
rl rimworld profiles save vanilla
rl rimworld profiles save vanilla --overwrite
rl rimworld profiles apply vanilla --yes
rl rimworld profiles delete vanilla --yes
rl rimworld profiles export vanilla ./vanilla.json --yes
rl rimworld profiles export vanilla ./ModsConfig.xml --yes
rl rimworld profiles import ./vanilla.json
rl rimworld profiles import ./ModsConfig.xml --name shared
rl rimworld profiles import ./ModsConfig.xml --name shared --overwrite
```

Profiles are JSON files under `<launcher data>/rimworld/profiles/<name>.json` with `schemaVersion`,
`name`, `gameVersion`, `savedAt` and `activeMods`. Names are one safe path segment: separators,
traversal, Windows device names and trailing dots/spaces are rejected. Writes are atomic, overwrite
is explicit, and applying a profile goes through the same guarded `ModsConfig.xml` writer as sorting.

Before a profile is written, it is compared with the install. A `gameVersion` mismatch, a missing
Core/DLC package, or a required dependency that is not installed refuses the apply with the stable
finding code in the message (`profile-version-mismatch`, `profile-missing-dlc`,
`profile-missing-dependency`). A missing local mod and an installed dependency the profile leaves out
are warnings: the profile is still written and the payload lists `missingMods` and `findings`.
Dependency alternatives satisfy the check just as they do in the sorter.

`profiles import` also accepts RimPy/RimSort `ModsConfig.xml`-shaped XML, and `profiles export`
writes that shape when the destination ends in `.xml`; the JSON shape remains the launcher's own
portable format. An XML export writes the installed official package ids into `knownExpansions` (Core
and every installed DLC), which is what RimWorld itself stores, rather than an empty list. A machine
without an install writes an empty list instead of inventing expansions.

### Storage and kernel

The ecosystem declares the game tree as a borrowed root and two owned roots: the game's
configuration folder (`<config>/Config`) and the launcher's RimWorld data folder (profiles, rules,
settings, Workshop records and ModsConfig backups). The borrowed game root is what lets the shared
launch workflow grant the working area the process starts in. The game's `Saves` folder is declared
sealed user content and is never written.

Every profile save, import, export and delete, every settings save or clear, every rules import, and
every `ModsConfig.xml` write is planned as kernel steps relative to one of those roots and applied
through the platform journal. A plan that is refused writes nothing. Applying a profile is also the
ecosystem's reconcilable plan (`rl plan apply <profile> --kind eco:rimworld/install`), so the same
steps serve both surfaces. A launch names the install itself (`install:local`) and goes through the
shared launch workflow as a detached process the platform starts and journals; the executable, its
fixed arguments and the environment are exactly those of a direct launch. A Steam-owned install
without a native executable is handed to the Steam client, which owns that process and its exit.

## Mod sources

- Official: every `<content>/Data/<name>/About/About.xml`, with the canonical Core/Royalty/
  Ideology/Biotech/Anomaly/Odyssey order first.
- Local: `<content>/Mods/<dir>/About/About.xml`, including one nested author directory.
- Workshop: every already-downloaded Steam Workshop item for app `294100` that has
  `About/About.xml` and `PublishedFileId.txt`.

Malformed mods are skipped with a typed issue instead of hiding the rest of the catalog. Duplicate
package ids report both paths. A missing `ModsConfig.xml` is created from the installed official
packages, preserved on later writes together with every unknown element and attribute.

## Safety and limits

- No SteamCMD, no third-party Workshop download and no game download. Workshop installs go through
  the Steam client's own pipeline; Workshop mods already on disk are read directly.
- No Steam Web API key and no text search; id, collection id and Steam Community links are the
  supported inputs.
- No Steam Workshop database. Dependency metadata comes from each installed mod's own `About.xml`
  (plus imported rules); a mod that is not installed cannot contribute its dependencies or
  Workshop link to a profile apply.
- No community rules are bundled. Import the Community Rules Database explicitly; without one the
  sorter uses only each mod's own metadata.
- No write to `ModsConfig.xml` or the Mods folder while `RimWorld`/`RimWorldLinux`/`RimWorldWin64`
  is running; RimWorld rewrites the configuration on exit.
- No sandbox: imported mods are ordinary files in the game's Mods folder.
- Steam is optional. Status and every mod command work with a GOG/direct install and no store.

## Verification

The module suite runs the shipping parser, dispatcher, module registration, share adapter and game
status against a temporary install, a temp config root and a scripted process table:

```bash
dotnet test tests/Re.Module.RimWorld.Tests
```

The ecosystem suite covers XML parsing, versioned metadata, dependency alternatives, community
rules, load folders, load ordering, cycles, profiles (including ModsConfig XML), discovery for 1.6
and 1.7 layouts, Workshop collection expansion/update checks and kernel steps:

```bash
dotnet test tests/Re.Eco.RimWorld.Tests
```

The owning repository gate runs both plus every other module suite:

```bash
./gate.sh --game rimworld
```
