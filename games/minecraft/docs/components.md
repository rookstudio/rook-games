# Instance component graph

The Minecraft module's component graph is the contract between an instance descriptor, metadata resolution, install planning and launch assembly—not a feature catalogue.

## Model and resolution

Fixed roots: `net.minecraft` at instance game version, plus optional loader (`Fabric`, `Quilt`, `Forge`, `NeoForge`, `LiteLoader`). Everything else is a `MinecraftComponent` in `eco.minecraft/instance/<id>`:

| Field | Meaning |
|---|---|
| `Uid` / `Version` | Metadata component uid / exact version, or `local.<digest>` / `sha256-<prefix>` for local jars |
| `Name` / `Enabled` / `Order` | Display override / contributes to graph / merge order (higher wins `group:artifact` collision) |
| `Jar` | Optional instance-relative jar under `patches/` for local component |
| `MainClass` / `Tweakers` / `JvmArguments` | Optional main-class override, LaunchWrapper `--tweakClass` list, extra JVM tokens |

Stored on `MinecraftInstance.Components`; disabled pins remain so they can be re-enabled without retyping. Base game/loader never duplicated and cannot be removed here.

`MinecraftComponents.Roots` builds roots from game/loader/enabled metadata components; local components are not metadata roots and `ApplyProfile` applies them after resolution. Per-instance metadata wrapper: selected component keeps version + user order; every `requires`/`recommends`/`autoResolve` edge whose uid is a selected component uid is removed before dependency resolution (pin replaces exact dependency pin, e.g. LWJGL); edges for unselected uids stay untouched (real loader conflicts still fail); merger sorts by `Order` and library dedup keeps higher-order entry per `group:artifact`. `Enabled` evaluated before wrapper: disabled component contributes no root and relaxes no edge.

Local jars: `component add-local` resolves/bounds source (1 B–512 MiB, `.jar`, readable zip central directory), hashes and derives `local.<sha256 prefix>` unless caller supplies `local.*` uid, atomically copies to `patches/<uid>-<file>.jar`, records relative jar path + optional main class/tweaker/JVM tokens. Launch adds jar as `LibraryEntry` with absolute `LocalPath`; ReLib classpath builder uses path directly, install describer skips local entries (no published address); missing/escaping jar refused before process assembly. Local components are instance-owned intent, not reproducible by repair.

## Commands, payloads, refusals

```text
rl minecraft component list [--instance INSTANCE]
rl minecraft component add UID COMPONENT-VERSION [--name NAME] [--order N] [--instance INSTANCE]
rl minecraft component add-local PATH [--uid local.ID] [--name NAME] [--order N]
    [--main-class CLASS] [--tweak-class CLASS] [--jvm-args TOKENS] [--instance INSTANCE]
rl minecraft component enable|disable UID|order UID N|remove UID [--instance INSTANCE]
```

Payloads: `MinecraftComponentListView` (complete graph incl. base/loader rows) and `MinecraftComponentChangeView` (instance, action, changed component, resulting count). `instance show` publishes `components` fact (`none`, `N pinned`, or `N pinned (M disabled)`).

Refusals/bounds: reserved base uids (`net.minecraft` + five loader uids) cannot be pinned; metadata pin must be served at exact version by active source; uid unique per instance (add replaces pin); local uids start `local.`; source jars bounded/path-checked; local names reduced to safe file part and target proven under instance storage root; order `-1000..1000`; tweakers/main classes/JVM tokens length- and control-checked.

Archive round trip: export writes metadata pins as ordinary `mmc-pack.json` components; local component adds `localJar`, `mainClass`, `tweakers`, `jvmArguments` (launcher-specific, ignored elsewhere) while jar archived as ordinary file under `patches/`. Import validates `localJar` + archived file exists before recording; loader-derived mapping components reported and re-derived rather than pinned. Pack inspection keeps real non-loader pins as component roots and records them on import; derived mapping components dropped.

Boundaries: no `patches/*.json` interpreter (local supports classpath/main class/tweaker/JVM args; arbitrary asset/launch-argument patches need versioned schema); local jars are not native-classifier sources (metadata/ReLib handles native selection); local jar not content-addressed in store, so deleting it is a launch-time missing-file refusal, not repair; no desktop component editor yet (typed payloads are the surface).

Verification:

```bash
dotnet test tests/Re.Eco.Minecraft.Tests/Re.Eco.Minecraft.Tests.csproj
dotnet test tests/Re.Module.Minecraft.Tests/Re.Module.Minecraft.Tests.csproj
dotnet test libs/ReLib/tests/ReLib.Engine.Tests/ReLib.Engine.Tests.csproj
dotnet test libs/ReLib/tests/ReLib.Mods.Import.Tests/ReLib.Mods.Import.Tests.csproj
cd rook-games && ./gate.sh --game minecraft
./rook/workspace/verify.sh --repo rook-games --allow-dirty
```

Hermetic tests cover pin override, dependency conflict removal, disabled roots, local application, missing/escaping jars, command round trips, archive export/import, pack pin import. Opt-in network smoke used a real `org.lwjgl3 3.3.6` pin and built a conflict-free plan; see [`live.md`](live.md).
