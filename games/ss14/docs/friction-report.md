# SS14 integration: friction report

Date: 2026-12-05. This report records what blocked the first `games/ss14` integration, which
platform seams were missing, what was changed in the follow-up platform pass, and what remains
deliberately open.

## Resolution status

Closed by the follow-up platform pass:

- interactive secret prompts (`IPrompt.AskSecretAsync`);
- provider-neutral credential input (`AccountLoginRequest.AskCredentials`);
- public account write seam (`IAccountRegistrar`);
- typed launch identity (`LaunchIdentity`/`LaunchIdentityMode`) instead of a raw identity string;
- approved launch description is authoritative; SS14 no longer re-plans in `StartAsync`;
- hidden commands (`CommandAttribute.Visibility`) and raw argument passthrough (`[Passthrough]`);
- inherited environment scrubbing for child processes;
- module-owned process sessions with output capture and stop (`IProcessSessions`);
- neutral subject/facts on `GameStatus`, neutral `GameProgress`, test fixtures;
- SS14 account, redial, redaction and per-server probe changes;
- desktop secret-prompt handling, neutral subject/facts rendering and a generated renderer for the
  platform's `LauncherServerBrowserList` payload.

Still open and honestly listed in `rook/docs/known-gaps.md`:

- cross-process stop of a kernel-supervised launch; `IProcessSessions` covers module-owned
  processes, not the approved launch workflow;
- full YAML parsing for upstream `manifest.yml`, native loader packaging and a signed official
  module release.

## 1. Platform seams

### 1.1. Account login only supported a device-code challenge

`IAccountProvider.LoginAsync(AccountLoginRequest, ct)` originally carried only
`AccountChallengePresenter` and `Name`. SS14 needs username, password and TOTP.

The first pass worked around this with a game-specific `rl ss14 account add`, an
`RL_SS14_PASSWORD` environment variable and casts to the concrete `AccountService` /
`AccountRepository`.

Resolution:

- `IPrompt.AskSecretAsync` masks terminal input and sends a `secret` prompt frame to a GUI;
- `AccountLoginRequest.AskCredentials` lets a provider ask for username/password/TFA through the
  account surface;
- `IAccountRegistrar` is the public add/refresh/logout contract;
- SS14 uses the prompt and the registrar, and no longer reads a credential from the environment.

### 1.2. No process session handle

`IProcessStarter.StartAsync` returns only after the child exits. A long-lived process had no
platform handle for status, logs or stop, so SS14 kept a file lock, a `RunningClient` row and a
direct `Process.Kill`.

Resolution:

- `IProcessSession`/`IProcessSessions` in `Re.Platform` own a module-started long-lived process,
  capture bounded output, expose its exit and stop it;
- `ProcessSupervisor` keeps the journal/capability path for approved launches;
- the remaining gap is a cross-process stop for a kernel-supervised launch, recorded in
  `known-gaps.md`.

### 1.3. Child processes inherited launcher environment

`ProcessSupervisor` created a `ProcessStartInfo` and only added the requested environment; the
rest of the launcher environment was inherited. A credential-shaped variable could therefore reach
a game.

Resolution:

- `ProcessSpec.ScrubSensitiveEnvironment` defaults to true;
- inherited names containing `PASSWORD`, `PASSWD`, `SECRET`, `TOKEN`, `CREDENTIAL`, `API_KEY`,
  `APIKEY`, `PRIVATE_KEY`, `ACCESS_KEY` or `AUTH_KEY` are removed unless the request explicitly
  names them;
- `IProcessSessions` applies the same scrub and supports explicit output censoring.

SS14 also clears and redacts its own launch material before writing a session log.

### 1.4. Double launch planning and a stringly identity

`LaunchWorkflow` calls `DescribeAsync`, then `StartAsync`; SS14 re-resolved the server, engine and
content inside `StartAsync`. The identity was a raw string, and SS14 used the empty string as an
anonymous sentinel.

Resolution:

- `LaunchRequest.Identity` is `LaunchIdentity?` with `Default`, `Named(id)` and `Anonymous`;
- `Offline` remains a separate execution mode;
- `StartAsync` must start the approved `LaunchDescription` verbatim; SS14 does exactly that and no
  longer performs a network or cache resolution in the start path;
- a regression test asserts that starting the approved description performs zero HTTP requests.

### 1.5. No hidden commands or raw argv passthrough

`CommandAttribute` had no visibility, so `ss14 client` and `ss14 redial` appeared in help. Redial
needed an arbitrary engine argument tail, which was joined into a `--commands` string.

Resolution:

- `CommandAttribute.Visibility = Hidden` maps to Respect.CommandLine's existing hidden visibility;
- `[Passthrough] string[]` binds the tokens after `--` without declaring them as ordinary
  parameters;
- SS14 marks both internal commands hidden and redial consumes raw arguments;
- generated Unix and Windows launcher scripts forward the tail after `--`.

Respect.CommandLine already implemented hidden visibility and `UnparsedTokens`; the platform
adapter, not the library, was the missing piece.

### 1.6. `IGameStatus` was instance-only

SS14 has no instance model. `ContributesInstances = false` worked, but the overview had no neutral
way to show the selected server or account/engine facts.

Resolution:

- `GameStatus.SelectedSubject` (`GameSubjectRef(kind, id, displayName)`) names a non-instance
  subject;
- `GameStatus.Facts` carries stable display facts;
- `LauncherGameView` and the desktop model carry both;
- SS14 publishes its selected server and `account`/`engine`/`auth` facts.

### 1.7. GUI surface

SS14 typed payloads existed at the command level, but the desktop had no native server browser.
The generic command form and raw payload fallback were the only route.

Resolution:

- secret prompts now render as obscured input;
- `selectedSubject` and `facts` render as neutral workspace sections;
- `rl servers` aggregates every game's `IServerBrowser` into `LauncherServerBrowserList`, and the
  desktop has a generated renderer for that neutral payload; SS14 contributes its hub/favorite
  source with no game-specific Dart page.

### 1.8. Operation-centric progress

`ModuleOptions.Progress` is an `IProgress<OperationProgress>` with an operation id, files and
bytes; a module doing a standalone engine install had to invent an operation.

Resolution:

- `GameProgress` is a neutral stage/item/byte snapshot;
- `ModuleOptions.GameProgress` and `Report(GameProgress)` are the module-facing sink;
- the host maps it onto its operation view;
- SS14 uses it for engine/content progress.

### 1.9. Test harness gaps

SS14 had to hand-write HTTP, content-server, key and account fixtures.

Resolution in `Re.Module.Testing`:

- `TestHttpHandler` with recorded requests and routes;
- `TestAccounts` with repository, provider registry, secret vault and registrar;
- `TestProcessSessions` over a real local process-session host under a temp root;
- `RecordingGameProgress`;
- `TestPrompt.AnswerSecret`;
- `ModuleTestHost` seeds `IProcessSessions` and a recording game-progress sink.

## 2. Upstream SS14 friction

1. **Auth has no device-code flow.** Username/password/TFA is the only path. This was the main
   reason the account contract had to grow a credential prompt.
2. **The loader is not in the engine zip.** The official launcher ships `SS14.Loader` and a .NET
   runtime separately. The module's built-in in-process loader uses `Robust.LoaderApi`, mounts the
   content DB/overlay and calls `ILoaderEntryPoint`.
   Risks: engine code runs in the launcher process, `Default ALC` can see conflicting assemblies,
   and native libraries (`libsodium`, SDL/OpenAL) are host-provided. A standalone loader apphost or
   the official loader remains preferable for a release package.
3. **The content protocol is de facto, not a specification.** `OPTIONS` headers, pre-compressed
   stream flags, zstd, legacy zip, `manifest.yml` and the SQLite schema are learned from the
   upstream launcher source. The implementation has protocol tests and live probes, but the
   contract is not frozen upstream.
4. **`manifest.yml` is YAML.** The module parses the top-level `modules:` subset. Inline lists,
   anchors and nested structures are not supported; a full parser or a strict schema with a typed
   refusal is still the safer end state.
5. **`/info` is heterogeneous.** `connect_address` can be empty, `auth.mode` is a string,
   `statusData`/tags vary in case and `run_level` is numeric. The parser is tolerant and merges
   `/info`, `/status` and the hub snapshot.
6. **Engine module versions use minimum-engine ranges and redirects.** A strict resolver and tests
   are required; upstream manifests can change.
7. **Server probes need their own budget.** The shared `HttpClient.Timeout` is 100 seconds. SS14 now
   uses a 5-second linked token per `/info`/`/status` probe and bounded parallelism (8) for hub and
   favorite refreshes.

## 3. Module debt

- `SS14ContentStore` and `SS14Operations` remain large. Splitting them into manifest/download,
  database, verification, engine-install, content-install and launch-planning classes is still
  worthwhile; this pass did not attempt a behavior-neutral split.
- The in-process loader remains a documented workaround; external `SS14.Loader` remains supported
  through `RL_SS14_LOADER`.
- Native library packaging is not solved. The module uses the host's `libsodium`/SDL/OpenAL.
- The package is unsigned unless `RL_MODULE_SIGNING_KEY` is set.
- A graphical end-to-end launch against a live authenticated server was not run; protocol, engine
  download/verification, content manifest and loader probes were.

## 4. Verification

```text
cd rook-games && ./gate.sh
-> GAMES GATE GREEN

dotnet test games/ss14/tests/Re.Eco.SS14.Tests/Re.Eco.SS14.Tests.csproj
-> Passed: 39, Failed: 0
```

Live probes from the implementation pass:

- official hub: 188 servers;
- `ss14://play.carp.gg:28968`: engine `290.0.5`, fork `carpmosia`, auth required;
- content manifest: 7111 entries, Blake2b matched;
- Robust engine `298.0.0`: downloaded, SHA-256 and Ed25519 verified;
- engine module `Robust.Client.WebView 288.1.0` resolved from the upstream manifest;
- packed module loaded by the real `rl`; status, servers, sessions, repair and play preview worked.

The current package hash is recorded by the owning `rook-games` gate and mirrored into
`rook-registry/registries/ss14`.
