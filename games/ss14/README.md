# Space Station 14

A native Space Station 14 integration for Rook. It replaces the original launcher for the common
paths: browse official and custom hubs, sign in with SS14 accounts, resolve the exact RobustToolbox
engine and content the server publishes, verify it, launch it under Rook's supervisor, and hand a
[redial](https://github.com/space-wizards/SS14.Launcher) back to the launcher. It does not patch the
client, spoof authentication, or bypass server rules.

The module is a game module, not a launcher branch. Rook's shared composition still contains no
game name; install it with:

```bash
rl module registry install ss14
```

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
rl ss14 redial -- :RedialWait C... R...
rl ss14 client

rl ss14 hub list
rl ss14 hub add NAME URL
rl ss14 hub remove HUB --yes
rl ss14 favorite add ADDRESS [--name NAME]
rl ss14 favorite remove ADDRESS --yes
rl ss14 favorite list
rl ss14 history [--limit N]
rl ss14 history clear --yes

rl ss14 account list
rl ss14 account add --username NAME [--tfa CODE]
rl ss14 account use ACCOUNT
rl ss14 account refresh ACCOUNT
rl ss14 account remove ACCOUNT --yes

rl ss14 engine list
rl ss14 engine install VERSION [--module NAME[,NAME]] --allow-download
rl ss14 engine remove VERSION [--force] --yes
rl ss14 content list
rl ss14 content verify [--deep]
rl ss14 content clean [--keep N] --yes
rl ss14 storage
rl ss14 sessions
rl ss14 stop --pid PID --yes
rl ss14 stop --all --yes
rl ss14 logs [--name FILE] [--tail N]
rl ss14 repair [--shallow] --yes
rl ss14 doctor
rl ss14 settings [--extra-args "..."] [--clear]

rl game verify eco:ss14 [--instance install]
rl game repair eco:ss14 --yes [--allow-download]
rl diagnose --game eco:ss14 --instance install [--source session-log|launcher-log|content-db]
```

`--json` returns the typed payload named on each command: `SS14ServerList`, `SS14PlayView`,
`SS14EngineList`, and so on. The flat fields remain the plain-text truth.

## Servers and hubs

The official hub is `https://hub.spacestation14.com/`, with the upstream fallback mirror used only
when the primary is unreachable. `RL_SS14_HUB` adds comma- or semicolon-separated hubs; user hubs
added with `rl ss14 hub add` are stored in the module's durable state. A hub snapshot is cached for
five minutes and is served, marked stale, when the hub is offline. Favorites and history survive a
hub failure and never require the network to list.

Search covers name, description, address and tags. Region, language, role-play level, whitelist,
18+, player count and favorites/history are first-class filters. Sorting is by players (default),
name or address. A direct `ss14://`/`ss14s://` address bypasses the hub list; the module reads the
server's own `/info` and `/status` endpoints.

## Accounts and authentication

The host-trusted `accounts.ss14` account-provider component carried by the SS14 package registers
the `ss14` account provider; the game module consumes it through Rook's shared account directory
and secret vault. Guest sign-in and refresh fail closed because account registration remains
host-owned; under `force-guest` the component is skipped and local/server play remains available.
`rl ss14 account add --username NAME` authenticates against
`https://auth.spacestation14.com/` (or `RL_SS14_AUTH_URL`), prompts for the password, and selects the
account for the `ss14` consumer. The password is never stored and never read from the environment;
the returned login token is stored by the account service and is projected into a launch only as a
one-operation secret. `rl account login ss14` uses the same provider-neutral credential prompt.
`RL_SS14_AUTH_FALLBACK_URL` customizes the fallback mirror.

Tokens refresh through the shared account service. A server whose auth mode is `Disabled` receives
no token. `Optional` servers accept an anonymous launch. `Required` servers refuse before any engine
starts unless an SS14 account is selected. `--anonymous` deliberately suppresses the token, so a
server that requires auth refuses rather than silently falling back. `ROBUST_AUTH_TOKEN` is only
resolved at process start; it is never printed in a preview, plan or log.

## Engine and content

The engine and module manifests are read from the official Robust CDN:

- `https://robust-builds.cdn.spacestation14.com/manifest.json`
- `https://robust-builds.cdn.spacestation14.com/modules.json`

`RL_SS14_BUILDS_URL` and `RL_SS14_MODULES_URL` point at a fork or a local mirror. A configured URL is
the only source: when it is unreachable the command refuses with `ss14.manifest-unreachable` naming
that URL, and a cache written from another source is ignored. It never falls back to the official
CDN or its mirror, so a fork install cannot silently receive an official engine. Version redirects
are followed; an `insecure: true` build is refused. The platform archive is selected from the
running RID (with an explicit `RL_SS14_RID` override). Every downloaded engine and engine module is
checked against the published SHA-256 and Ed25519 signature before it is installed. The official
public key is the same one the upstream launcher ships. `RL_SS14_PUBLIC_KEY` accepts another PEM
file or PEM text for a fork.

Content follows the current manifest protocol and the legacy ZIP protocol:

- Manifest mode reads `Robust Content Manifest 1`, verifies the declared Blake2b-256, downloads only
  missing blobs through `X-Robust-Download-Protocol: 1`, verifies every blob hash, and stores blobs
  by hash so forks and versions share them.
- ZIP mode verifies the published SHA-256, ingests every entry, and reuses blobs already present.
- `manifest.yml` is read for engine-module dependencies; module versions are resolved against the
  engine version and installed as separate versioned directories.
- The content database is the exact schema the upstream loader reads (`Content`,
  `ContentManifest`, `ContentVersion`, `ContentEngineDependency`, `RunningClient`), so the engine's
  own loader path sees a normal SS14 content store.
- Pre-compressed manifest streams and per-file Zstandard blobs are supported.
- Interrupted downloads leave a temporary file, never a half-written content version; the next run
  is incremental.
- `rl ss14 content verify --deep` re-hashes every stored blob. `rl ss14 content clean --yes` keeps
  the newest versions and every version a running client recorded in `RunningClient`, then removes
  orphans and vacuumes the database.

## Launch, redial and bundles

`rl ss14 play ADDRESS --allow-launch` resolves the server, accepts a changed privacy policy only
with `--accept-policy`, prepares the engine/content environment, and starts one supervised process.
Without `--allow-launch` it prints the plan and the next command. Without `--allow-download` it
never downloads; the refusal names the consent flag.

The default engine host is the module's own in-process loader inside a fresh `rl ss14 client`
process. It verifies the engine archive signature, loads `Robust.Client` from the archive, mounts the
content database and an optional overlay ZIP, and invokes the engine's documented
`ILoaderEntryPoint`. The launcher is self-contained, so this does not require an installed .NET
runtime or the official launcher. `RL_SS14_LOADER` selects an external `SS14.Loader` executable when
one is already installed; that path uses the same environment and signature checks.

The engine receives the upstream launch contract: `--username`, `--launcher`, `--connect-address`,
`--ss14-address`, `build.*` cvars, and the `ROBUST_AUTH_*` variables from the account projection.
The engine's redial call goes to a generated `ss14-launcher` script that runs
`rl ss14 redial -- "$@"` (or `%*` after `--` on Windows), decodes the upstream `C`/`R` tokens, waits
for the old client to exit, and starts the next server through a fresh supervised `play`. The
handoff preserves the identity the session declared: an anonymous session spawns `--anonymous`, a
named account spawns `--account ID`, and a redial never silently switches between them. The engine's
`R` reason travels as `--redial-reason` and the successor writes it into its session log. A redial is
non-interactive, so it runs only when the target's exact privacy-policy version was already
accepted; otherwise it refuses with `ss14.privacy-policy` and names
`rl ss14 play ADDRESS --accept-policy` instead of silently accepting or changing identity. The
handoff clears every auth and loader variable before the successor starts, so a token never leaks
between sessions. The session log keeps a redacted copy of the engine console: every current
`ROBUST_AUTH_*` value is replaced with `[redacted]` before it reaches disk.

`rl ss14 bundle PATH` reads `rt_content_bundle.json`. A bundle with `manifest.yml` is ingested as a
normal content version. A replay with a `base_build` but no `manifest.yml` installs the base content
and passes the original bundle as the loader overlay ZIP, reusing the base blobs instead of copying
hundreds of megabytes. `server_gc` becomes `DOTNET_gcServer=1`. Bundles never connect to a live
server, and their engine version comes from the bundle metadata or the base build.

Every built-in host writes a session log under `logs/`. `rl ss14 sessions` reads the
`RunningClient` rows the engine itself records, and `rl ss14 stop --pid ... --yes` only signals a
PID whose main module still matches the recorded path. `rl ss14 logs` shows the newest log. Two
launches are refused while a session lock is held, in this process and across launcher processes,
so a double click cannot start two clients on one content version.

## Diagnostics and verification

`rl game verify eco:ss14` is read-only: it checks every installed Robust engine archive against its
SHA-256 and Ed25519 signature, every engine module the selected (most recently used) content version
pins, and that version's blobs by Blake2b. `ChecksKind` is `manifest`: the count is manifest entries,
not raw files, and module directories are checked by their install marker and presence because the
engine-module manifest publishes no per-file hashes. Findings carry the exact archive, module
directory or `content.db` path. `rl game repair eco:ss14 --yes --allow-download` restores a damaged
engine at the same version and never follows a manifest redirect to another version; a redirect is
reported and the archive is left untouched. A damaged content version is removed through the
content store's existing repair path for a same-version re-download on the next play. Without
`--allow-download`, repair changes nothing and says so.

`rl diagnose --game eco:ss14 --instance install` reads the newest client session log, the launcher
failure journal (`logs/launcher.log`) and the content database. It reports stable codes for a native
library load failure, a missing or expired auth token, an engine/module/content download failure, an
unreachable server and a content integrity failure; every finding carries bounded, redacted evidence
and a next command. The run never writes, launches or reaches the network. Engine user-data logs are
not read because the module has no verified path for them.

## Storage and safety

Data lives under `$XDG_DATA_HOME/rook/ss14` (or `RL_SS14_ROOT`): `content.db`, `engines/`,
`modules/`, `cache/`, `loader/` and `natives/`. The content database is de-duplicated across forks
and versions. `rl ss14 storage` reports database, engine, module, cache and total bytes; `rl ss14
content clean` protects versions with a live `RunningClient` row; `rl ss14 content verify` reports
missing/corrupt blobs; `rl ss14 repair --yes` removes damaged engines and content versions so the
next play re-downloads them; `rl ss14 doctor` reads the same local state and reports actionable
findings.

Server content is not sandboxed. The module verifies upstream build signatures and refuses insecure
builds, but a fork's content runs with the game's authority. Connect only to servers you trust. The
module never reads or writes the official launcher's account store, never patches `Robust.Client`,
and never weakens a server's authentication policy.

## Settings

| Setting | Purpose |
|---|---|
| `RL_SS14_ROOT` | Replace the module data root. |
| `RL_SS14_HUB` | Extra hub base URLs, comma/semicolon separated. |
| `RL_SS14_NO_DEFAULT_HUBS` | Suppress the built-in official hub. |
| `RL_SS14_AUTH_URL` | Primary SS14 auth base URL. |
| `RL_SS14_AUTH_FALLBACK_URL` | Fallback auth base URL. |
| `RL_SS14_BUILDS_URL` | Robust build manifest URL; the only build source when set. |
| `RL_SS14_MODULES_URL` | Robust engine-module manifest URL; the only module source when set. |
| `RL_SS14_PUBLIC_KEY` | Ed25519 public key PEM text or path. |
| `RL_SS14_LOADER` | External `SS14.Loader` executable. |
| `RL_SS14_RID` | Override the runtime identifier used to pick engine archives. |

## Engineering notes

The integration retrospective — platform seams, upstream SS14 friction, module debt and priorities
— moved to the workspace friction necrology:
[`rook/workspace/friction/reports/ss14-integration-2026-12-05.md`](https://github.com/rookstudio/rook/blob/main/workspace/friction/reports/ss14-integration-2026-12-05.md).
It is a design note, not a runtime contract.

## Build and verification

```bash
cd rook-games
dotnet build rook-games.slnx --configuration Release --nologo
dotnet test games/ss14/tests/Re.Eco.SS14.Tests/Re.Eco.SS14.Tests.csproj --configuration Release
dotnet test games/ss14/tests/Re.Module.SS14.Tests/Re.Module.SS14.Tests.csproj --configuration Release
./scripts/package-all.sh ss14
```

The unit tests cover URI canonicalization, hub fallback and cache staleness, manifest parsing and
hashing, tag filtering, token refresh/denial mapping, engine redirect/signature verification, the
content protocol's incremental and legacy paths, base-build overlays, running-client protection,
launch arguments and the auth placeholder, sharing, and module conformance/dispatch. Live hub and
server checks are deliberately not part of the unit gate; use `rl ss14 server ADDRESS` against a
server you trust.
