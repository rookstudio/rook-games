# Adding an official game

Status: current · Owner: rook-games · Read next: [../README.md](../README.md)

Before creating a directory here, check whether the game is a typical Steam + BepInEx 5 +
Thunderstore game. Those are **generated data packs** in the `recipes` module, not compiled
modules and not hand-written manifests: `rook-modules/tools/Re.Tool.EcosystemSync` emits
`packs/<id>.json` from the pinned Thunderstore ecosystem snapshot whenever the game has a Steam
app, a BepInEx 5 loader archive, an executable and a data folder. `rl recipe catalog` already lists
every Thunderstore game with its support state and a reason when no pack exists.

To add such a game, refresh the supply in `rook-modules`:

```bash
cd rook-modules
scripts/ecosystem-refresh.sh
./gate.sh
```

Do not edit a generated pack; add a reviewed exception to
`modules/Re.Module.Recipes/catalog/overrides.json` only when the automation cannot express the
game. A compiled module is for behavior the shared family cannot express (Minecraft Java, Hytale,
SS14, custom installers, protocols, native paths that are not a closed primitive, BepInEx 6
IL2CPP, or another loader family).

A compiled game is a self-contained corner under `games/<id>/`. The launcher stays game-free: it
discovers the module, reads `module.json`, and calls the contracts below. This guide is the release
checklist, not a suggestion.

## 1. Own one corner

```text
games/<id>/
  src/Re.Eco.<Game>/             ecosystem, plans, discovery, durable state
  modules/Re.Module.<Game>/      startup module, IGameStatus, product surface
  tests/                         ecosystem and module tests
  registries/<id>/               source.json + modules/<id>.json
  scripts/package-module.sh      calls the shared package pipeline
```

Do not put a game name, game package, adapter or branch in `rook/`, `rook-core/` or `Re.Module.Sdk`.
If another game needs the same primitive, move the primitive to the SDK or a shared module first.

## 2. Make the module real

The module project must:

- target the repository's `net10.0` settings and set `<ModuleProject>true</ModuleProject>`;
- reference `Re.Module.Sdk`, `Re.Product` and only the shared services it actually uses;
- declare `[assembly: LauncherModuleContract(ModuleContract.Version)]`;
- implement `ILauncherModule` with a stable `Id`, one `ModuleCommandGroup`, and command classes using
  `re.product/<id>.…`;
- call `builder.AddGame(new <Game>GameStatus(...))` for a game;
- register a separate product plugin for the `rl <id>` surface.

`module.json` is part of the contract:

```json
{
  "schemaVersion": 3,
  "kind": "game",
  "distribution": "registry",
  "version": "1.0.0",
  "id": "<id>",
  "assembly": "Re.Module.<Game>.dll",
  "entry": "Re.Module.<Game>.<Game>Module",
  "minHostApi": 4,
  "settings": [],
  "capabilities": [],
  "contributes": {
    "games": [
      { "id": "eco:<id>", "name": "<Game>", "storeIds": { "steam": "<appid>" } }
    ]
  }
}
```

`version` drives the assembly version and archive name. The registry source entry must name the same
version and package file, or packaging fails. `contributes.games` is the schema-3 catalog the
launcher reads without loading the assembly; `storeIds` is optional but should name the Steam app id
when the game is discovered through Steam. Schema 3 requires a non-empty catalog for `kind: "game"`.

A game that works offline without the accounts module declares
`"afterOptional": ["accounts"]` alongside schema 3. That orders the game after accounts when
present, ignores the hint when absent, and never makes offline play unloadable. Do not use a
required `after` edge for that case.

## 3. Implement `IGameStatus`

`IGameStatus` is the launcher's game card. It must be local and read-only:

- `Id` is `eco:<id>`; `DisplayName` is the game's public name.
- Report readiness as ordered `ReadinessStep`s with a concrete next command for each failure.
- Report `InstallState`, `InstallDetail` and `InstallEvidence` from a real source
  (`steam-appmanifest`, a verified manifest, a local discovery result), never a guess.
- Select the subject the product surface should open (`SelectedSubject`).
- Publish `SelectedIdentity` for the selected account or offline profile, and `NextCommand` when
  the next step is an exact dispatchable command. Keep `Next` as the prose compatibility string.
- Put stable machine facts in `Facts`; do not put presentation in them.
- Never install, download, launch or write during inspection.

Optional capabilities stay on the same status object. `IContentGame` lists, searches and plans;
`IContentApply` is the consented mutation path and must refuse before any effect when `Confirmed`
or a required network grant is absent. Use `ContentInstanceIds.Single` when the game has one install
and no platform instance model, and report apply progress with `ContentApplyStages` so the platform
does not parse game-specific stage text. The platform commands are
`rl content list|search|plan|install`; a game-specific command may remain over the same service.

## 4. Build the `rl <id> status` page

Return the flat `ResultField` list (the plain and `--json` truth) and one `FetchView`:

```csharp
ProductPresentation.Fetch(
    heading,
    new FetchEmblem("<Game>", "<id>"),
    sections,
    next,
    <Game>Logo.Art);
```

Rules:

- Use the shared `FetchIcon` values; do not add a renderer or glyph language per game.
- The heading is the game plus the selected account/profile, when one exists.
- Facts are grouped by source (Steam, install, mods, account), not by visual preference.
- `--json` must remain usable without art; art is presentation only.
- `Next` is exactly one command that moves the setup forward.

## 5. Logo policy

Every official game page ships the game's own logo. A status page without art draws no emblem at
all — the renderer never invents block letters or a name abbreviation.

A logo is acceptable only when:

- it is real game artwork — an official wordmark, icon or logo supplied by the game or its publisher;
- it was not generated from the game name, invented to fill a gap, or produced by an image model;
- it is stored as a 32 by 32 indexed sprite in `modules/Re.Module.<Game>/<Game>Logo.cs` and built
  with `FetchArt.FromPixels`;
- each row is exactly 32 characters, `.` is transparent, letters `A`–`Z` index the palette, and the
  palette contains at most 26 colours;
- the game README records the artwork source and attribution/licence; the module never downloads
  the logo at runtime;
- a test asserts every rendered line is at most 32 cells wide (and the expected line count).

Reference implementation:

```csharp
internal static class <Game>Logo
{
    internal static readonly FetchArt Art = FetchArt.FromPixels(
        ["#…", "#…"],
        [
            "................................",
            // exactly 32 rows, 32 cells each
        ]);
}
```

Shipped pages with art use `HytaleLogo.Art`, `RimWorldLogo.Art` and `TerrariaLogo.Art`.
Pages without a bundled logo use the neutral placeholder.

## 6. Package, registry, tests

- Add the game's module, ecosystem and test projects to `rook-games.slnx`. The solution is the
  build graph; a project left out of it is not built or tested by the gate.
- Add the game's `source.json` and `modules/<id>.json`.
- Add `scripts/package-module.sh` delegating to `scripts/package-game-module.sh <id> <csproj>`.
- Add ecosystem tests for parsing, state and refusal paths; module tests for the command root and
  the logo canvas.
- The shared packaging/conformance test discovers `games/*/modules/*/module.json` automatically and
  loads every discovered module as a game. Never add the game to a hardcoded game array in a test:
  the manifest is the registration point.
- Package the child registry with `scripts/package-all.sh <id>` before running the gate.
- Run `./gate.sh` from `rook-games`; it must print `GAMES GATE GREEN`.
- If the module changes shared launcher behaviour, run the owning `rook` gate too.

## Release checklist

- [ ] Every module, ecosystem and test project is listed in `rook-games.slnx`.
- [ ] `module.json` is `kind: "game"`, `schemaVersion: 3`, `minHostApi: 4`, declares
      `contributes.games`, and matches the registry version.
- [ ] `builder.AddGame(...)` is present and the game card is read-only.
- [ ] `rl <id> status` returns fields plus a `FetchView`.
- [ ] The page supplies a real 32×32 `FetchArt` logo, with provenance recorded.
- [ ] No game name leaked into shared launcher code.
- [ ] `scripts/package-all.sh <id>` rebuilt the child registry before the gate ran.
- [ ] Tests and `rook-games/gate.sh` are green.
