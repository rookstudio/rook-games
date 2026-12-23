# Space Station 14

Native SS14 integration replacing the upstream launcher for common paths: browse official/custom hubs, sign in with SS14 accounts, resolve the exact RobustToolbox engine and content the server publishes, verify it, launch under Rook's supervisor, and hand a redial back to the launcher. It does not patch the client, spoof authentication or bypass server rules. Rook core stays game-free; install with `rl module registry install ss14`.

## Surface

```text
rl ss14 status
rl ss14 servers [--hub ID] [--search TEXT] [--tag TAG] [--region CODE] [--language CODE]
                [--rp none|low|med|high] [--min-players N] [--favorites] [--history]
                [--sort players|name|address] [--limit N] [--refresh] [--offline]
rl ss14 server ADDRESS [--hub ID]
rl ss14 play ADDRESS [--account ACCOUNT] [--anonymous] [--accept-policy]
                     [--allow-download] [--allow-launch] [--args "..."]
rl ss14 bundle PATH [--account ACCOUNT] [--allow-download] [--allow-launch]
rl ss14 redial -- :RedialWait C... R... | rl ss14 client
rl ss14 hub list|add NAME URL|remove HUB --yes
rl ss14 favorite add ADDRESS [--name NAME]|remove ADDRESS --yes|list; history [--limit N]|clear --yes
rl ss14 account list|add --username NAME [--tfa CODE]|use ACCOUNT|refresh ACCOUNT|remove ACCOUNT --yes
rl ss14 engine list|install VERSION [--module NAME[,NAME]] --allow-download|remove VERSION [--force] --yes
rl ss14 content list|verify [--deep]|clean [--keep N] --yes
rl ss14 storage | sessions | stop --pid PID --yes | stop --all --yes | logs [--name FILE] [--tail N]
rl ss14 repair [--shallow] --yes | doctor | settings [--extra-args "..."] [--clear]
rl game verify eco:ss14 [--instance install]; rl game repair eco:ss14 --yes [--allow-download]
rl diagnose --game eco:ss14 --instance install [--source session-log|launcher-log|content-db]
```

`--json` returns typed payloads (`SS14ServerList`, `SS14PlayView`, `SS14EngineList`, ...); flat fields remain plain-text truth.

## Servers, hubs, accounts

Official hub `https://hub.spacestation14.com/` with upstream fallback only when unreachable. `RL_SS14_HUB` adds comma/semicolon hubs; `rl ss14 hub add` persists. Hub snapshot cached five minutes and served marked stale offline; favorites/history survive hub failure without network. Search covers name/description/address/tags; region/language/RP level/whitelist/18+/player count/favorites/history are filters; sorting players (default), name, address. Direct `ss14://`/`ss14s://` bypasses list and reads server `/info` + `/status`.

`accounts.ss14` host-trusted component registers the `ss14` provider; module consumes shared account directory/secret vault. Guest sign-in/refresh fail closed (registration host-owned); under `force-guest` component is skipped and local/server play remains. `rl ss14 account add --username NAME` authenticates against `https://auth.spacestation14.com/` or `RL_SS14_AUTH_URL`, prompts password, selects account for `ss14`; password never stored or read from env; login token stored by account service, projected into launch as one-operation secret. `rl account login ss14` uses same provider-neutral prompt. `RL_SS14_AUTH_FALLBACK_URL` customizes fallback. Tokens refresh through shared service. `Disabled` auth servers get no token; `Optional` allow anonymous; `Required` refuse before engine unless selected account; `--anonymous` suppresses token so required server refuses. `ROBUST_AUTH_TOKEN` resolved only at process start, never printed in preview/plan/log.

## Engine, content, launch

Engine/module manifests come from `https://robust-builds.cdn.spacestation14.com/{manifest,modules}.json`; `RL_SS14_BUILDS_URL`/`RL_SS14_MODULES_URL` override and become the only source (unreachable => `ss14.manifest-unreachable` naming URL; cache from another source ignored; never falls back to official CDN/mirror). Version redirects followed; `insecure: true` refused. Platform archive chosen by running RID (`RL_SS14_RID` override). Every engine/module checked against published SHA-256 + Ed25519 signature (official key = upstream launcher's; `RL_SS14_PUBLIC_KEY` accepts PEM file/text for forks).

Content follows manifest and legacy ZIP protocols: manifest mode reads `Robust Content Manifest 1`, verifies Blake2b-256, downloads missing blobs with `X-Robust-Download-Protocol: 1`, verifies every hash, stores by hash shared across forks/versions; ZIP mode verifies published SHA-256, ingests entries, reuses blobs; `manifest.yml` supplies engine-module deps resolved against engine version into versioned dirs; content database matches upstream loader schema (`Content`, `ContentManifest`, `ContentVersion`, `ContentEngineDependency`, `RunningClient`); pre-compressed manifest streams and per-file Zstandard supported; interrupted downloads leave temp file, next run incremental. `content verify --deep` re-hashes every blob; `content clean --yes` keeps newest + live `RunningClient` versions, removes orphans and vacuums DB.

`play ADDRESS --allow-launch` resolves server, accepts changed privacy policy only with `--accept-policy`, prepares engine/content env and starts one supervised process; without `--allow-launch` prints plan/next command; without `--allow-download` never downloads (refusal names flag). Default engine host is module's in-process loader in fresh `rl ss14 client`: verifies archive signature, loads `Robust.Client`, mounts content DB + optional overlay ZIP, invokes documented `ILoaderEntryPoint`; self-contained (no installed .NET or official launcher). `RL_SS14_LOADER` selects external `SS14.Loader` with same env/signature checks. Engine gets upstream launch contract (`--username`, `--launcher`, `--connect-address`, `--ss14-address`, `build.*` cvars, `ROBUST_AUTH_*`) and redial script `ss14-launcher` runs `rl ss14 redial -- "$@"` (or `%*` after `--` on Windows), decodes `C`/`R` tokens, waits for old client, starts next supervised `play`. Identity preserved: anonymous -> `--anonymous`, account -> `--account ID`; `R` reason -> `--redial-reason` and successor session log. Redial is non-interactive: only when target privacy-policy version already accepted, else `ss14.privacy-policy` naming `play ADDRESS --accept-policy`. Handoff clears auth/loader vars before successor; session log redacts every current `ROBUST_AUTH_*` value to `[redacted]`.

`bundle PATH` reads `rt_content_bundle.json`: with `manifest.yml` ingests normal content version; replay with `base_build` and no manifest installs base content and passes original bundle as loader overlay ZIP (reuses base blobs); `server_gc` -> `DOTNET_gcServer=1`; bundle never connects to live server; engine version from bundle metadata or base build. Every built-in host writes session log under `logs/`; `sessions` reads `RunningClient` rows; `stop --pid` only signals PID whose main module still matches recorded path; `logs` shows newest; two launches refused while session lock held across processes.

Diagnostics/verify: `rl game verify eco:ss14` read-only checks every installed engine archive SHA-256 + Ed25519, every engine module pinned by selected (most recently used) content version, and that version's blobs by Blake2b; `ChecksKind=manifest` (manifest entry count; module dirs checked by install marker/presence since module manifest has no per-file hashes); findings carry archive/module/`content.db` path. `repair --yes --allow-download` restores damaged engine at same version, never follows manifest redirect to another version (reports redirect, leaves archive); damaged content version removed through store repair path for same-version re-download on next play; without `--allow-download` changes nothing. `diagnose` reads newest session log, `logs/launcher.log` failure journal and content DB; stable codes for native load failure, missing/expired token, engine/module/content download failure, unreachable server, content integrity failure; bounded redacted evidence + next command; never writes/launches/networks; engine user-data logs not read (no verified path).

Storage/safety: `$XDG_DATA_HOME/rook/ss14` (`RL_SS14_ROOT`) with `content.db`, `engines/`, `modules/`, `cache/`, `loader/`, `natives/`; DB deduplicated across forks/versions; `storage` reports bytes; `clean` protects live rows; `verify` reports missing/corrupt; `repair --yes` removes damaged engine/content for re-download; `doctor` reports local findings. Server content not sandboxed: signatures verified, insecure builds refused, but fork content runs with game authority — connect only to trusted servers. Never reads/writes official launcher accounts, patches `Robust.Client` or weakens auth policy.

Settings: `RL_SS14_ROOT` (data root), `RL_SS14_HUB` (extra hubs), `RL_SS14_NO_DEFAULT_HUBS`, `RL_SS14_AUTH_URL`, `RL_SS14_AUTH_FALLBACK_URL`, `RL_SS14_BUILDS_URL`, `RL_SS14_MODULES_URL` (sole source when set), `RL_SS14_PUBLIC_KEY`, `RL_SS14_LOADER`, `RL_SS14_RID`.

Engineering retrospective moved to [`rook/workspace/friction/reports/ss14-integration-2026-12-05.md`](https://github.com/rookstudio/rook/blob/main/workspace/friction/reports/ss14-integration-2026-12-05.md) (design note, not runtime contract).

```bash
cd rook-games
dotnet build rook-games.slnx --configuration Release --nologo
dotnet test games/ss14/tests/Re.Eco.SS14.Tests/Re.Eco.SS14.Tests.csproj --configuration Release
dotnet test games/ss14/tests/Re.Module.SS14.Tests/Re.Module.SS14.Tests.csproj --configuration Release
./scripts/package-all.sh ss14
```

Unit tests cover URI canonicalization, hub fallback/cache staleness, manifest parsing/hashing, tag filtering, token refresh/denial mapping, engine redirect/signature verification, content protocol incremental/legacy paths, base-build overlays, running-client protection, launch args/auth placeholder, sharing and module conformance/dispatch. Live hub/server checks not in unit gate; use `rl ss14 server ADDRESS` against trusted server.
