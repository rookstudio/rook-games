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
  "schemaVersion": 5,
  "packageFormat": 2,
  "kind": "game",
  "distribution": "registry",
  "version": "1.0.0",
  "id": "<id>",
  "assembly": "Re.Module.<Game>.dll",
  "entry": "Re.Module.<Game>.<Game>Module",
  "minHostApi": 5,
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
version and package file, or packaging fails. `contributes.games` is the catalog the launcher reads
without loading the assembly; `storeIds` is optional but should name the Steam app id when the game
is discovered through Steam. Schema 5 requires a non-empty catalog for `kind: "game"`.

A game that works offline without the accounts module declares
`"afterOptional": ["accounts"]`. That orders the game after accounts when present, ignores the hint
when absent, and never makes offline play unloadable. Do not use a required `after` edge for that
case.

## 2a. One module model, signed grants and placement

Official and third-party game modules use one authoring and integration model: declarative
commands and descriptors plus typed host-owned capabilities and operations. The same code must
pass guest-runtime registration and acceptance. Official-only admission, trust and placement are
not a second API: official status changes admission, trust and placement only, never the module
API surface, and in-process official execution is a host placement adapter rather than a second
module model. Privileged effects — launch/process, content deploy, accounts/session material, HTTP
and selected files — stay host-owned for both placements ([ADR 0009](https://github.com/rookstudio/rook/blob/main/docs/adr/0009-unified-game-module-contract.md)).

Every official game module must ship a signed `sandbox.grants.json` capability declaration beside
`module.json` and pass guest-runtime acceptance. The declaration states least privilege for guest
execution; it is not a module-selected mode and not an authority grant. Official packages are
accepted with or without it. Third-party modules are not guest-only by default: a new module ships
without `sandbox.grants.json` (the scaffold omits it) and runs in-process with the full
`IModuleConfiguration` API; adding signed grants opts it into guest placement and acceptance. Host
policy `modules.placement` (`RL_MODULE_PLACEMENT`) applies one ladder to official and third-party
modules: `official-guest` (default: granted modules -> guest when available; ungranted and
guest-unavailable -> in-process), `official-in-process` (official add-ons trusted fast path;
third-party modules keep the grant/no-grant ladder), `in-process` (compatibility escape hatch:
guest sandbox disabled for every admitted module) or `force-guest` (emergency/strict: signed grants
and guest runtime required, no in-process fallback; unsandboxed grants ignored). An explicit
per-module unsandboxed grant (CLI/API/backend/desktop UI) overrides guest placement for a granted
package outside `in-process`/`force-guest`; protected release members stay in-process and are not
grant-eligible. Guest placement is qualified on Linux x86-64 only. On platforms without a guest
runtime, granted and ungranted modules resolve in-process under the non-strict policies; `force-guest`
refuses grants-bearing modules with no in-process fallback. Policy is host-owned, has no module or
guest toggle, and changes apply on startup or the next generation, never per invocation. The
per-module unsandboxed opt-in is dangerous (full launcher-user rights; signature is admission
control, not a sandbox), requires a reviewed plan hash + explicit confirmation (API `ConsentGrant`
with `Write` + `Execute`), is bound to exact module identity/profile, fails closed on malformed
store, is invalidated by any update/identity change, has no guest-failure fallback and leaves an
audited tombstone; desktop UI exposes reviewed plan, grant and revoke flows with exact plan-hash
acknowledgement.

One signed package carrying grants must run in-process under `in-process`/`official-in-process`
or in the guest under policy/emergency without a different codebase. CI must exercise both
placements for grants-bearing official games. Third-party packages without grants run in-process
with the full `IModuleConfiguration` API by default; signed grants opt them into guest placement and
acceptance. Official packages without grants are accepted in transition in-process only (not
`force-guest` eligible), but do not add a new official game without signed grants and guest
acceptance. In-process code remains trusted and can technically bypass API conventions; the guest
placement is the enforced boundary. Current migration status:
Sunrise, SS14, the HoYo family (Genshin, Honkai, HSR, ZZZ), RimWorld, Terraria, Minecraft, Hytale
and DRG carry grants and guest tests. Hytale's and SS14's official game-specific account providers
are host-trusted components inside the single signed game packages (`components.json`), not
separate add-ons; account providers are not a guest contribution. DRG's required `drg-codec` pak codec is a
host-trusted component inside the single `drg` package (`components.json`) reached through the
generic `drg/pak-codec@1` contract lane and `ExtensionOperationScope`; `force-guest` refuses/skips
those components, so DRG pak operations and Hytale/SS14 account sign-in fail closed there while
the main guest modules still load. `drg-mint` is an independent optional community-style package,
not a component of `drg`; it contributes through `drg/integration@2` without modifying DRG source.

Guest-migrated games use the generic host-owned seams: request-carried launch `Arguments`,
`IExternalHandoff` for declared `store-app`/`external-uri` launchables with one-shot per-dispatch
process consent, `ISelectedFileAccess` for exact selected-file stage/export (2 GiB bound, no
links/special files; output parameters need `ParamEffect.Write`/`Delete`; the CLI normalizes
relative file/directory parameters against host cwd while daemon-originated relative invocations
remain uncovered), `IImportStaging` for directory imports, `IAccountLaunchWorkflow` for account-derived
launch secrets (declare the capability in manifest `capabilities`; map secret material names to
distinct placeholders; the host injects at the process boundary and returns only explicitly
non-secret visible facts; direct broker material/token calls stay refused) and `sandbox.grants.json`
`credentials[]` for host-resolved auth: `usage: "http"` header bindings (`header` + secret-looking
declared host `setting`, optional printable-ASCII `prefix`; injected per request/redirect hop only
for granted origins, never guest-visible), `usage: "launch"` placeholder material injected through
approved launch workflows (merged with account material), and `usage: "tool"` placeholder
substitution/censoring at `process-session.start`; values never reach guest configuration/bootstrap,
and `launchable.process-start` does not inject credentials. Supported guest contributions are
game/status, doctor probes, content-sort, share, netplay, server-browser (including join), launch
extensions, plugin attachments, vocabulary and fixed plugin exports; unsupported families remain
`accountProvider`, `storeIntegration` and `daemonHandler`. Module-defined contract extension points
use the generic bounded-JSON lane (`DefineExtensionPoint(ExtensionPointContractDeclaration, …)` +
`Contribute(…, ExtensionContractContribution, …)` + `IExtensionContractRuntime`); legacy CLR
generic extension points are in-process only and guest registration rejects them with
`guest.legacy-extension-point`; ContractGen schema v2 accepts optional `extensionPoints`
declarations and generates typed provider/client adapters with payload validation for their named
operations, while the generic lane still carries bounded opaque strict JSON. Large share payloads
and documents use host-owned chunked blob staging under the unchanged 48 KiB inner request and
64 KiB host-call envelopes; guest share apply receives host-derived one-shot dispatch consent only
for declared source prefixes and launchables needed by the approved apply. Persistent setup
roots require explicit module settings rather than ambient home discovery: RimWorld uses
`RL_RIMWORLD_DIR`/`RL_RIMWORLD_CONFIG`; Terraria uses `RL_TERRARIA_DATA`; Minecraft uses
`RL_PRISM_INSTANCES`; Hytale uses `RL_HYTALE_ROOT`/`RL_HYTALE_GAME_DIR`/`RL_HYTALE_USER_DATA`; the
HoYo family uses `RL_GENSHIN_DIR`, `RL_HONKAI_DIR`, `RL_HSR_DIR`, `RL_ZZZ_DIR` and
`RL_HOYOPLAY_DIR`; DRG uses `RL_DRG_DIR`; Steam handoff roots use
`RELIB_STEAM_ROOT`/`RL_STEAM_ROOT` for Steam discovery. Hytale and SS14 official account providers are host-trusted package components inside the
`hytale` and `ss14` game packages (`components.json`), not separate add-on modules; account
providers remain a non-guest contribution and those components are refused or skipped under
`force-guest` without guest grants. Shared game-agnostic account providers remain `rook-modules`
add-ons (`accounts.microsoft`, `accounts.elyby`). Native codecs and rich patch providers that own game-specific
help may live inside the game package as host-trusted components (`components.json`) when they are
required by the game, or ship as a separate independent package when they are optional providers
like Mint. Components may contribute generic contract operations and exchange on-disk files through
`ExtensionOperationScope` (for example `drg-codec`); a separate provider contributes through the
same public contract without modifying the game source.
A component is loaded in-process on the parent module's builder; publisher packages declaring
host-trusted components require a valid per-module unsandboxed grant, and `force-guest` refuses or
skips them.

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
- [ ] `module.json` is `kind: "game"`, `schemaVersion: 5`, `packageFormat: 2`,
      `minHostApi: 5`, declares `contributes.games`, and matches the registry version.
- [ ] `sandbox.grants.json` is signed and shipped beside `module.json`, the module uses the one
      shared authoring/integration model (no official-only API surface) and the generic guest seams
      (`IExternalHandoff`, `ISelectedFileAccess`, launch `Arguments`, `IAccountLaunchWorkflow` with
      manifest-declared capabilities, host-resolved `usage: http`/`launch`/`tool` credential grants
      with declared secret-looking host settings, supported contributions, contract extension
      points where used), and it passes
      guest-runtime registration and acceptance.
- [ ] Guest-migrated modules with persistent game/config/data roots declare and document explicit
      settings (for example `RL_RIMWORLD_DIR`, `RL_RIMWORLD_CONFIG`, `RL_TERRARIA_DATA`,
      `RL_PRISM_INSTANCES` (with `RL_KERNEL_STORE_ROOTS` additional content-store roots available
      under an approved `kernel-store` grant), `RL_HYTALE_ROOT`, `RL_GENSHIN_DIR`, `RL_HOYOPLAY_DIR`, `RL_DRG_DIR`,
      `RELIB_STEAM_ROOT`/`RL_STEAM_ROOT`) instead of relying on ambient home paths. Game-specific
      official account providers belong inside the game package as host-trusted components
      (`components.json`), not separate add-on modules; shared game-agnostic providers remain
      `rook-modules` add-ons. Game-specific native codecs/rich patch providers belong inside the
      game package as host-trusted components (`components.json`) when required by the game;
      optional independent providers such as Mint are separate packages that consume a public
      contract (publisher packages need a valid unsandboxed grant and are refused under
      `force-guest`).
- [ ] CI exercises both in-process and guest placements for the grants-bearing official module,
      and the module is included in the honest migration status until both pass.
- [ ] `builder.AddGame(...)` is present and the game card is read-only.
- [ ] `rl <id> status` returns fields plus a `FetchView`.
- [ ] The page supplies a real 32×32 `FetchArt` logo, with provenance recorded.
- [ ] No game name leaked into shared launcher code.
- [ ] `scripts/package-all.sh <id>` rebuilt the child registry before the gate ran.
- [ ] Tests and `rook-games/gate.sh` are green.
