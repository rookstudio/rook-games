# RimWorld

RimWorld is a first-class game module without a store requirement. A GOG or manually unpacked
install is enough; Steam is used only when a Steam library already contains app `294100`. The
launcher never downloads RimWorld itself.

The launcher core, CLI app and GUI contain no RimWorld words. Everything on this page comes from
`src/Re.Eco.RimWorld` (paths, XML, sorting, profiles, imports, launch) and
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

The game directory is resolved in this order, and the first candidate that looks like a RimWorld
install wins:

1. The explicit override saved by `rl rimworld setup`.
2. `RL_RIMWORLD_DIR`.
3. Known direct-install / GOG paths:
   - Linux: `~/GOG Games/RimWorld`, `~/Games/RimWorld`, `~/rimworld`, `~/RimWorld`,
     `~/.local/share/RimWorld`.
   - Windows: GOG Galaxy games, `Program Files/RimWorld`, and a Steam `common/RimWorld` folder.
   - macOS: `~/Applications/RimWorld.app`, `/Applications/RimWorld.app`, `~/GOG Games/RimWorld`.
4. Steam app `294100`, only when a discovered library already has its manifest.

The configuration root is:

- Linux: `$XDG_CONFIG_HOME` (or `~/.config`)/`unity3d/Ludeon Studios/RimWorld by Ludeon Studios`.
- Windows: `%USERPROFILE%/AppData/LocalLow/Ludeon Studios/RimWorld by Ludeon Studios`.
- macOS: `~/Library/Application Support/RimWorld`.

`RL_RIMWORLD_CONFIG` overrides it, and `rl rimworld setup --config-dir` overrides both.

The game version is read from `Version.txt` or `Data/Version.txt`; for example
`1.6.4633 rev1270` reports major/minor `1.6`. Mod compatibility uses that major/minor pair.

## Commands

```bash
rl rimworld status
```

Shows the game directory, version, install source, configuration file, mod counts and whether the
game is running. This is the shared fetch-style status page, not a wall of facts.

```bash
rl rimworld setup [--game-dir PATH] [--config-dir PATH] [--clear]
```

Persists explicit locations in `<launcher data>/rimworld/settings.json`. A game directory that does
not contain `Data`, `Version.txt` or a recognized executable is refused.

```bash
rl rimworld play
rl rimworld play --allow-launch
rl rimworld play --allow-launch --args "-quicktest"
```

The first form previews the exact native program and arguments. `--allow-launch` starts
`RimWorldLinux`, `RimWorldWin64.exe` (or `RimWorldWin.exe`) or the macOS app directly. Steam is a
fallback only for an install that came from Steam and has no runnable executable. A running game is
never launched twice.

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
  Odyssey.
- `brrainz.harmony` and `zetrith.prepatcher` are pinned before ordinary mods when present.
- `modDependencies` and `loadAfter`/`forceLoadAfter` put the named mod before the dependent mod.
- `loadBefore`/`forceLoadBefore` put the current mod before the named target.
- Alphabetical package id is the deterministic tie-break.
- The sorter reports cycles (including their members), missing active dependencies, incompatible
  active pairs, unsupported game versions, duplicate package ids and active ids that are not
  installed. Only cycles, missing dependencies and active ids that are not installed require
  `--force`; the others are diagnostics. Status reports `Load order: needs sort` and points at
  `rl rimworld mods sort --apply` until the active list matches the computed order.

```bash
rl rimworld mods validate
```

Read-only report of every diagnostic above, with counts for duplicates, missing dependencies,
cycles, incompatibilities and unsupported versions.

```bash
rl rimworld mods import ./MyMod --yes
rl rimworld mods import ./MyMod.zip --yes
rl rimworld mods import ./MyMod.zip --name MyMod --yes
```

Copies a directory or extracts a `.zip` into `<game>/Mods`. One wrapper directory is allowed; the
single folder containing `About/About.xml` becomes the mod. An existing target is never
overwritten. Archive entries with absolute paths, `..`, or symbolic links are rejected, so a zip
cannot escape the Mods folder. `--yes` is required.

### Workshop

```bash
rl rimworld mods install 2557224146 --allow-launch
rl rimworld mods install https://steamcommunity.com/sharedfiles/filedetails/?id=2557224146 --enable --allow-launch
rl rimworld mods outdated
rl rimworld mods update --allow-launch
```

`install` reads the item's published metadata from Valve's public file endpoint — no account and no
API key — asks the running Steam client to download it, waits for a settled `About.xml`, and records
which package id the item became in `<launcher data>/rimworld/workshop.json` through the same
journaled writer every other launcher-owned RimWorld file uses. Steam owns the content: the launcher
does not create a subscription, does not download from a third-party host, and does not write a game
file. `--enable` adds the resulting package ids to the active set after the download settles, and
refuses while RimWorld runs.

`outdated` compares every recorded item with the publication stamp Steam stores beside the
downloaded copy. It makes no network call, so it cannot claim an update Steam does not have.
`update` re-downloads only the items whose stamp changed and rewrites the record.

Text search of the Workshop needs a Steam Web API key and is deliberately not offered; an id or a
Steam Community link is the supported input. The same surface answers the platform command:

```bash
rl content update policy eco:rimworld --mode on-launch
rl content update list --game eco:rimworld --check
rl content update apply eco:rimworld --yes
```

Enabling a mod now enables the installed dependencies it declares, transitively, and says so in the
plan's warnings. A dependency that is not installed stays a blocking conflict.

### Profiles

```bash
rl rimworld profiles list
rl rimworld profiles save vanilla
rl rimworld profiles save vanilla --overwrite
rl rimworld profiles apply vanilla --yes
rl rimworld profiles delete vanilla --yes
rl rimworld profiles export vanilla ./vanilla.json --yes
rl rimworld profiles import ./vanilla.json
rl rimworld profiles import ./vanilla.json --name shared --overwrite
```

Profiles are JSON files under `<launcher data>/rimworld/profiles/<name>.json` with `schemaVersion`,
`name`, `gameVersion`, `savedAt` and `activeMods`. Names are one safe path segment: separators and
traversal are rejected. Writes are atomic, overwrite is explicit, and applying a profile goes
through the same guarded `ModsConfig.xml` writer as sorting.

### Storage and kernel

The ecosystem declares the game tree as a borrowed root and two owned roots: the game's
configuration folder (`<config>/Config`) and the launcher's RimWorld data folder (profiles,
settings and ModsConfig backups). The borrowed game root is what lets the shared launch workflow
grant the working area the process starts in. The game's `Saves` folder is declared sealed user
content and is never written.

Every profile save, import, export and delete, every settings save or clear, and every
`ModsConfig.xml` write is planned as kernel steps relative to one of those roots and applied through
the platform journal. A plan that is refused writes nothing, and a write replaces the exact bytes
the old atomic path produced. Applying a profile is also the ecosystem's reconcilable plan
(`rl plan apply <profile> --kind eco:rimworld/install`), so the same steps serve both surfaces. A
launch names the install itself (`install:local`) and goes through the shared launch workflow as a
detached process the platform starts and journals; the executable, its fixed arguments and the
environment are exactly those of a direct launch. A Steam-owned install without a native executable
is handed to the Steam client, which owns that process and its exit.

## Mod sources

- Official: `<game>/Data/<Core|Royalty|Ideology|Biotech|Anomaly|Odyssey>/About/About.xml`.
- Local: `<game>/Mods/<dir>/About/About.xml`, including one nested author directory.
- Workshop: every already-downloaded Steam Workshop item for app `294100` that has
  `About/About.xml` and `PublishedFileId.txt`.

Malformed mods are skipped with a typed issue instead of hiding the rest of the catalog. Duplicate
package ids report both paths. A missing `ModsConfig.xml` is created from the installed official
packages, preserved on later writes together with every unknown element and attribute.

## Safety and limits

- No community rules database and no dependency metadata beyond each mod's own `About.xml`.
- No SteamCMD, no Workshop download and no game download. Workshop mods appear only when Steam has
  already downloaded them.
- No write to `ModsConfig.xml` or the Mods folder while `RimWorldLinux`/`RimWorldWin64`/`RimWorld`
  is running; RimWorld rewrites the configuration on exit.
- No sandbox: imported mods are ordinary files in the game's Mods folder.
- Steam is optional. Status and every mod command work with a GOG/direct install and no store.

## Verification

The module suite runs the shipping parser, dispatcher, module registration, share adapter and game
status against a temporary install, a temp config root and a scripted process table:

```bash
dotnet test tests/Re.Module.RimWorld.Tests
```

The ecosystem suite covers XML parsing, load ordering, cycles, profile containers and kernel
steps. The repository gate runs both plus every other module suite:

```bash
dotnet test tests/Re.Eco.RimWorld.Tests
./gate.sh
```
