# Adding an official game

Status: current · Owner: rook-games · Read next: [../README.md](../README.md)

First check whether the game is a typical Steam + BepInEx 5 + Thunderstore game. Those are **generated data packs** in `recipes`, not compiled modules: `rook-modules/tools/Re.Tool.EcosystemSync` emits `packs/<id>.json` when the game has a Steam app, a BepInEx 5 loader archive, an executable and a data folder; `rl recipe catalog` lists every Thunderstore game and its support reason. To add one, refresh the supply in `rook-modules` (`scripts/ecosystem-refresh.sh; ./gate.sh`). Do not edit a generated pack; add a reviewed exception to `Re.Module.Recipes/catalog/overrides.json` only when automation cannot express it. A compiled module is for behaviour outside the family: Minecraft Java, Hytale, SS14, custom installers/protocols, native paths not a closed primitive, BepInEx 6 IL2CPP or another loader family.

A compiled game is a self-contained corner under `games/<id>/` (or a shared descriptor-driven family corner such as `games/hoyo/`); this guide is the release checklist.

## 1. Own one corner

```text
games/<id>/
  src/Re.Eco.<Game>/          ecosystem, plans, discovery, durable state
  modules/Re.Module.<Game>/   startup module, IGameStatus, product surface
  tests/                      ecosystem and module tests
  registries/<id>/            source.json + modules/<id>.json
  scripts/package-module.sh   delegates to shared package pipeline
```

A compiled module normally owns one game. A shared descriptor-driven family may be one module contributing multiple `contributes.games` entries and multiple command roots; HoYo is the precedent (`games/hoyo/modules/Re.Module.HoYo` contributes four games with roots `genshin`, `honkai`, `hsr`, `zzz`, one shared library and one package/registry/grants union). Declare each game root in that game's `contributes.games[].roots`; put unrelated shared roots such as `library` in `contributes.commandRoots`; never declare the same root in both.

Never put a game name, package, adapter or branch in `rook/`, `rook-core/` or `Re.Module.Sdk`; move shared primitives to the SDK or a shared module first.

## 2. Make the module real

The module project must target the repository `net10.0` settings with `<ModuleProject>true</ModuleProject>`, reference `Re.Module.Sdk`, `Re.Product` and only needed shared services, declare `[assembly: LauncherModuleContract(ModuleContract.Version)]`, implement `ILauncherModule` (stable `Id`, one `ModuleCommandGroup` per owned command root, commands `re.product/<root>.…`), call `builder.AddGame(new <Game>GameStatus(...))` for each contributed game, and register a product plugin per command root. A shared family reuses the same module, assembly and composition seam across its contributed games.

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
      {
        "id": "eco:<id>",
        "name": "<Game>",
        "roots": ["<id>"],
        "storeIds": { "steam": "<appid>" }
      }
    ]
  }
}
```

`version` drives assembly version and archive name; the registry source entry must match version/package file. `contributes.games` is read without loading the assembly; `roots` lists each game's owned command roots (a game module normally has one), while unrelated shared roots such as `library` belong in `contributes.commandRoots` and must never overlap; `storeIds` is optional but should name the Steam app id when Steam-discovered. Schema 5 requires a non-empty catalog for `kind: "game"`. An offline-capable game that does not require accounts declares `"afterOptional": ["accounts"]` (ordering when present, ignored when absent), never a required `after` edge.

### 2a. One module model, signed grants and placement

Official and third-party game modules use one authoring/integration model: declarative commands/descriptors plus typed host-owned capabilities/operations; the same code passes guest-runtime registration and acceptance. Official status changes admission/trust/placement only, never API surface; in-process official execution is a placement adapter, not a second model. Privileged effects (launch/process, content deploy, accounts/session material, HTTP, selected files) stay host-owned for both placements ([ADR 0009](https://github.com/rookstudio/rook/blob/main/docs/adr/0009-unified-game-module-contract.md)).

- Every new official game MUST ship a signed `sandbox.grants.json` capability declaration beside `module.json` and pass guest-runtime acceptance; it states least privilege for guest execution, is not a module-selected mode or authority grant. Official packages are accepted with or without it in transition (in-process only without grants, not `force-guest` eligible). Third-party modules ship without grants (scaffold omits it) and run in-process with full `IModuleConfiguration`; adding signed grants opts into guest placement/acceptance.
- Host policy `modules.placement` (`RL_MODULE_PLACEMENT`): `official-guest` (default: granted -> guest when available; ungranted/unavailable -> in-process), `official-in-process` (official add-ons fast path; third-party keeps grant ladder), `in-process` (compatibility escape hatch: guest disabled for all), `force-guest` (signed grants + guest required, no fallback; unsandboxed grants ignored). Explicit per-module unsandboxed grant overrides placement for a granted package outside `in-process`/`force-guest`; protected release members stay in-process and are not grant-eligible. Guest placement is qualified on Linux x86-64 only; on other hosts granted/ungranted resolve in-process unless `force-guest` refuses grants-bearing modules. Policy is host-owned per startup/generation, never per invocation.
- Per-module unsandboxed opt-in is dangerous (full launcher-user rights; signature is admission, not sandbox): reviewed plan hash + explicit confirmation (`ConsentGrant` with `Write`+`Execute`), bound to exact module identity/profile, fails closed on malformed store, invalidated by update/identity change, no guest-failure fallback, leaves audited tombstone; desktop exposes reviewed plan/grant/revoke with exact hash acknowledgement.
- One signed package carrying grants must run in-process under `in-process`/`official-in-process` and in guest under policy/emergency without a different codebase; CI exercises both for grants-bearing official games. Current migration: Sunrise, SS14, HoYo family (Genshin, Honkai, HSR, ZZZ), RimWorld, Terraria, Minecraft, Hytale and DRG carry grants and guest tests.
- Game-specific official account providers and required native codecs/rich patch providers live inside the game package as host-trusted components (`components.json`), not separate add-ons: `accounts.hytale`/`accounts.ss14`; DRG requires `drg-codec` through generic `drg/pak-codec@1` and `ExtensionOperationScope`. Components load in-process on the parent builder; publisher packages declaring host-trusted components require a valid per-module unsandboxed grant, and `force-guest` refuses/skips them (DRG pak ops and Hytale/SS14 sign-in fail closed; main guest modules still load). Optional independent providers like `drg-mint` are separate packages contributing to public contracts (`drg/integration@2`) without modifying game source. Shared game-agnostic providers remain `rook-modules` add-ons (`accounts.microsoft`, `accounts.elyby`).
- Guest-migrated games use generic host seams: request-carried launch `Arguments`; `IExternalHandoff` for declared `store-app`/`external-uri` launchables with one-shot per-dispatch consent; `ISelectedFileAccess` for exact selected-file stage/export (2 GiB bound, no links/special files; output params need `ParamEffect.Write`/`Delete`; CLI normalizes relative file/dir params against host cwd while daemon-originated relative invocations remain uncovered); `IImportStaging` for directory imports; `IAccountLaunchWorkflow` for account-derived launch secrets (declare capability in manifest, map secret names to distinct placeholders, host injects at process boundary and returns only non-secret visible facts; direct broker material/token calls refused); `sandbox.grants.json` `credentials[]` for host-resolved auth (`usage: "http"` header bindings to secret-looking host settings, optional printable-ASCII prefix, injected per hop only for granted origins/never guest-visible; `usage: "launch"` placeholder material through approved launch workflows; `usage: "tool"` placeholder substitution/censoring at `process-session.start`; values never reach guest config/bootstrap and `launchable.process-start` injects no credentials).
- Supported guest contributions: game/status, doctor probes, content-sort, share, netplay, server-browser (including join), launch extensions, plugin attachments, vocabulary, fixed plugin exports. Unsupported remain `accountProvider`, `storeIntegration`, `daemonHandler`. Contract extension points use generic bounded-JSON lane (`DefineExtensionPoint` + `Contribute` + `IExtensionContractRuntime`); legacy CLR generic points are in-process only (`guest.legacy-extension-point`); ContractGen schema v2 accepts optional `extensionPoints` for typed adapters with payload validation, generic lane keeps bounded strict JSON. Large share payloads/documents use host-owned chunked blob staging under unchanged 48 KiB inner / 64 KiB host-call envelopes; guest share apply gets host-derived one-shot dispatch consent only for declared source prefixes/launchables.
- Persistent setup roots require explicit module settings, not ambient home discovery: RimWorld `RL_RIMWORLD_DIR`/`RL_RIMWORLD_CONFIG`; Terraria `RL_TERRARIA_DATA`; Minecraft `RL_PRISM_INSTANCES` (plus `RL_KERNEL_STORE_ROOTS` under approved `kernel-store` grant); Hytale `RL_HYTALE_ROOT`/`RL_HYTALE_GAME_DIR`/`RL_HYTALE_USER_DATA`; HoYo `RL_GENSHIN_DIR`, `RL_HONKAI_DIR`, `RL_HSR_DIR`, `RL_ZZZ_DIR`, `RL_HOYOPLAY_DIR`; DRG `RL_DRG_DIR`; Steam discovery `RELIB_STEAM_ROOT`/`RL_STEAM_ROOT`.

## 3. Implement `IGameStatus`

Local, read-only game card: `Id` `eco:<id>`, public `DisplayName`; ordered `ReadinessStep`s with a concrete next command per failure; `InstallState`/`InstallDetail`/`InstallEvidence` from real source (`steam-appmanifest`, verified manifest, local discovery), never a guess; `SelectedSubject`; `SelectedIdentity` for selected account/offline profile and exact dispatchable `NextCommand` (keep `Next` prose compatibility); stable machine facts in `Facts`, never presentation; never install/download/launch/write during inspection.

Optional capabilities stay on the same object: `IContentGame` list/search/plan; `IContentApply` consented mutation refusing before effect when `Confirmed` or required network grant is absent; use `ContentInstanceIds.Single` for one install/no platform instance model and `ContentApplyStages` for progress. Platform commands: `rl content list|search|plan|install`; game-specific commands may remain over the same service.

## 4. Build the `rl <id> status` page

Return flat `ResultField` list (plain and `--json` truth) and one `FetchView` via `ProductPresentation.Fetch(heading, new FetchEmblem("<Game>", "<id>"), sections, next, <Game>Logo.Art)`. Use shared `FetchIcon` values (no per-game renderer/glyph language); heading is game + selected account/profile; group facts by source (Steam, install, mods, account), not visual preference; `--json` works without art (art is presentation only); `Next` is exactly one command moving setup forward.

## 5. Logo policy

Every official game page ships the game's own logo; without art the page draws no emblem (never invented block letters/abbreviation). A logo is acceptable only when it is real game artwork (official wordmark/icon/logo supplied by game or publisher), not generated from the name or by an image model, stored as a 32×32 indexed sprite in `modules/Re.Module.<Game>/<Game>Logo.cs` built with `FetchArt.FromPixels`; each row exactly 32 chars, `.` transparent, `A`–`Z` index the palette (≤26 colours); the game README records source/attribution/licence; no runtime download; a test asserts every rendered line ≤32 cells and expected line count. Shipped art: `HytaleLogo.Art`, `RimWorldLogo.Art`, `TerrariaLogo.Art`.

```csharp
internal static class <Game>Logo {
    internal static readonly FetchArt Art = FetchArt.FromPixels(["#...", "#..."], ["................................" /* 32 rows x 32 cells */]);
}
```

## 6. Package, registry, tests

Add module, ecosystem and test projects to `rook-games.slnx` (the build graph; projects outside it are not gated). Add `source.json` and `modules/<id>.json`. Add `scripts/package-module.sh` delegating to `scripts/package-game-module.sh <id> <csproj>`. Add ecosystem tests (parsing, state, refusals) and module tests (command root, logo canvas). The shared packaging/conformance test discovers `games/*/modules/*/module.json` automatically and loads every discovered module as a game; never add a hardcoded game array. Package the child registry with `scripts/package-all.sh <id>` before the gate. Run `./gate.sh` from `rook-games`; it must print `GAMES GATE GREEN`. If shared launcher behaviour changes, run the owning `rook` gate too.

## Release checklist

- [ ] Every module/ecosystem/test project listed in `rook-games.slnx`.
- [ ] `module.json` is `kind: "game"`, `schemaVersion: 5`, `packageFormat: 2`, `minHostApi: 5`, declares `contributes.games`, matches registry version.
- [ ] Signed `sandbox.grants.json` ships beside `module.json`; one shared model; generic guest seams used (`IExternalHandoff`, `ISelectedFileAccess`, launch `Arguments`, `IAccountLaunchWorkflow` with declared capabilities, host-resolved `usage: http/launch/tool` credential grants with declared secret-looking settings, supported contributions, contract extension points); passes guest registration/acceptance.
- [ ] Guest-migrated modules with persistent roots declare/document explicit settings (`RL_RIMWORLD_DIR`, `RL_RIMWORLD_CONFIG`, `RL_TERRARIA_DATA`, `RL_PRISM_INSTANCES` plus `RL_KERNEL_STORE_ROOTS` under `kernel-store` grant, `RL_HYTALE_ROOT`, `RL_GENSHIN_DIR`, `RL_HOYOPLAY_DIR`, `RL_DRG_DIR`, `RELIB_STEAM_ROOT`/`RL_STEAM_ROOT`) instead of ambient paths. Game-specific account providers live in-package as host-trusted components (`components.json`), not add-on modules; shared game-agnostic providers remain `rook-modules`; required game-specific codecs/rich patch providers live in-package, optional independent providers like Mint are separate packages consuming public contracts (publisher packages need valid unsandboxed grant, refused under `force-guest`).
- [ ] CI exercises both in-process and guest placements for the grants-bearing official module; migration status reflects both passing.
- [ ] `builder.AddGame(...)` present for every declared game and each game card read-only.
- [ ] `rl <id> status` returns fields plus `FetchView`.
- [ ] Real 32×32 `FetchArt` logo with provenance recorded.
- [ ] No game name leaked into shared launcher code.
- [ ] `scripts/package-all.sh <id>` rebuilt the child registry before the gate.
- [ ] Tests and `rook-games/gate.sh` are green.
