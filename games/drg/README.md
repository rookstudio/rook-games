Status: Experimental
Owner: DRG module
Read next: [Game integration](../../docs/adding-a-game.md)

# Deep Rock Galactic

Steam-owned DRG (app `548430`) with named Rook mod profiles and a local mod library. Steam owns install, updates and process; on Linux Steam runs the Windows build through Proton, so Steam handoff is the only launch path. The official package manages intent, mod library and profile pak: it builds/installs `mods_P.pak` from enabled profile mods without touching the base game pak. It does not patch cooked assets, install a proxy DLL/emblem or alter Steam launch options. It carries one required host-trusted component `drg-codec` for pak building; optional integration providers (e.g. Mint) are independent packages contributing through public `drg/integration@2`.

## Behaviour and commands

- Discovers Steam install, reads `FSD-WindowsNoEditor.pak`, builds/installs `mods_P.pak` atomically from enabled profile entries and current registry; stores named profiles, content-addressed mod library, backups and profile audit.
- Mod sources: local `--file` `.pak`/`.zip` (one pak; host-staged through `ISelectedFileAccess` in guest placement, raw paths in `sources` rejected there), direct HTTP(S) URL, or DRG mod.io catalogue link (resolves public web API, pulls declared dependencies; no account/token). Downloads capped at 2 GiB; duplicates refused; dependencies added/enabled together; missing/disabled dependency reported by `mods lint`.
- Published approval: mod.io `Verified`, `Approved` and `Sandbox` tags become normalized badges/facts (type tags such as `Auto-Verified` and requested `[AimedFor…]` tags are not approval); missing, conflicting or local/URL entries show `Unknown`. Enabled Sandbox and unconfirmed entries add profile-level warnings about Sandbox saves, achievements/multiplayer and Rook not changing or bypassing saves; Mint runtime is independent and never changes published approval.
- The launch picker offers **Official mod.io** (normal Steam launch, subscriptions managed on [mod.io](https://mod.io/g/drg)) and **Vanilla** (`-disablemodding`, which [can remove local mod downloads](https://www.deeprockgalactic.com/faq)). Neither creates a profile. Switching away from a managed integration can require applying a clean state first. Unrecognized integration files block launch. The Steam provider locates the game for guest mode without granting write access to the rest of the library.
- Profiles lists only your named sets. Their Mods page edits entries and load order, not official subscriptions. Inactive profiles never affect deployment. Edits do not rewrite `mods_P.pak`; a stale active profile needs applying before launch.
- Unsupported: other mod.io games, Workshop URLs, account-gated listings, `FSD/Mods`; no background update loop; never modifies `FSD/Saved` or Steam launch options.

```text
rl drg status | doctor
rl drg install --allow-launch
rl drg play [--allow-launch] [--args "..."] [--allow-write]
rl drg mods add|install --file ./MyMod.pak [--name NAME] [--allow-write]   # or <url...> [--allow-network]
rl drg mods apply [--allow-write] [--force] | uninstall [--yes] [--force]
rl drg mods list | lint [--deep] [--base] | verify | gc [--dry-run] [--allow-write --yes]
rl drg mods enable|disable|remove <names|all> | order <names...> | update <names|all> [--allow-network] [--allow-write]
rl drg mods outdated [--allow-network] | backups
rl drg profiles list|create <name>|clone <src> <dst>|use <name> --yes|delete <name> --yes
```

`--allow-write` gates library/game writes, `--allow-network` downloads, `--allow-launch` Steam handoff. `mods lint` reports path conflicts (winner/losers), case-only collisions, lone `.uasset`/`.uexp` halves, shader bytecode, non-asset files, outdated pak versions, empty paks, base-game overrides, duplicate content; `--deep` hashes library files and compares assets with game pak. `mods verify` checks recorded SHA-256 offline; `gc` removes unreferenced library paks + stale mod.io cache; `outdated` compares mod.io catalogue without download, and `update` records published approval metadata and skips unchanged published file ids; `backups` retains up to 3 Rook-built integration backups (atomic restore). `doctor` checks Steam/install/main pak/shared-depot owners/active profile/pak readability/Steam launch options/running state (also reaches `rl doctor`); `status` includes profile audit, conflicts, DLC ids, shared-depot count.

## Guest placement and updates

Ships signed `sandbox.grants.json`; runs as guest under default `official-guest`. Explicit roots: `RL_DRG_DIR`, `RELIB_STEAM_ROOT`/`RL_STEAM_ROOT`; Steam launch/install use declared `drg-steam` (store-app) and `steam-uri` launchables. Guest mod.io access limited to declared public origins; `--file` host-stages local files (raw paths in `sources` rejected); arbitrary third-party URLs fail closed; state/cache grants 1 GiB each. `drg-codec` is declared in `components.json` with no guest grants; DRG reaches it via `drg/pak-codec@1` + `ExtensionOperationScope`; `force-guest` refuses/skips it so pak ops fail closed while main guest module loads. `drg-mint` is not referenced by DRG; when installed it contributes to `drg/integration@2` and follows host placement for its own package.

Managed updates: `rl content update policy eco:drg --mode on-launch`, `rl content update list --game eco:drg --check` (catalogue compare, no download; caches normalized approval tags under `cache/modio-approval.json` without rewriting profiles, so legacy entries gain honest badges on the next read), `rl content update apply eco:drg --yes` (refresh entries then apply profile; non-active profiles refresh in place and report active unchanged).

## Layout and verification

Launcher state `<launcher-data>/drg/`: `active-profile`, `profiles/<name>/profile.json` (including optional normalized `modIoApproval`), `library/<sha256>.pak`, `build/<profile>-<digest>.pak`, `backups/<id>.{pak,json}`, `cache/` (including `modio-approval.json`), `profiles.lock`. Game state: `FSD/Content/Paks/FSD-WindowsNoEditor.pak` (game-owned), `FSD/Content/Paks/mods_P.pak` (Rook output), optional external `FSD/Binaries/Win64/x3daudio1_7.dll`. Module writes only `mods_P.pak`, backups and launcher state; never Steam/base pak/executable or `FSD/Saved`.

```bash
dotnet test tests/Re.Module.Drg.Tests
dotnet test tests/Re.Eco.Drg.Tests
RL_DRG_LIVE=1 dotnet test tests/Re.Eco.Drg.Tests --filter LiveModIoContract
```

Ecosystem tests cover pak inspection, content-addressed library, profiles/locking/refusal, registry merging, lint, backups, doctor; opt-in live check resolves a real mod.io mod and signed download URL.
