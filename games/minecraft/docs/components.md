# Instance component graph

This document describes the Minecraft module's component graph as it exists in the code. It is not
a catalogue of game features: it is the contract between an instance descriptor, metadata
resolution, install planning and launch assembly.

## Model

An instance has two fixed roots:

- `net.minecraft` at the instance's game version;
- the optional loader component (Fabric, Quilt, Forge, NeoForge or LiteLoader).

Everything else is a `MinecraftComponent` in `eco.minecraft/instance/<id>`:

| Field | Meaning |
|---|---|
| `Uid` | Metadata component uid, or `local.<digest>` for a local jar |
| `Version` | Exact metadata version, or `sha256-<prefix>` for a local jar |
| `Name` | Optional display override |
| `Enabled` | Whether the component contributes to the graph |
| `Order` | Merge order; higher wins a `group:artifact` library collision |
| `Jar` | Optional instance-relative jar, always under `patches/`, for a local component |
| `MainClass` | Optional main-class override contributed by a local component |
| `Tweakers` | LaunchWrapper tweaker classes emitted as `--tweakClass` |
| `JvmArguments` | Extra JVM argument tokens contributed by the component |

The list is stored on `MinecraftInstance.Components`. A disabled component stays in the descriptor
so it can be re-enabled without retyping its uid and version. The base game and loader are never
duplicated in this list and cannot be removed here.

## Resolution

`MinecraftComponents.Roots` builds the root list from the game, the loader and every enabled
metadata component. Local components are not metadata roots; `MinecraftComponents.ApplyProfile`
applies them after resolution.

Resolution goes through a per-instance metadata wrapper:

1. A selected component keeps its selected version and receives the user's `Order`.
2. Every `requires`, `recommends` and `autoResolve` edge whose uid is one of the selected component
   uids is removed before the dependency resolver sees it. This is what lets a pin replace an exact
   dependency pin, for example a different LWJGL release than the game manifest names.
3. Edges for uids the user did not select are untouched, so a loader's real dependency conflicts
   still fail loudly.
4. The merger sorts components by `Order`. Library deduplication keeps the entry from the higher
   order for one `group:artifact`, which is the mechanism that makes a pin effective.

`Enabled` is evaluated before the wrapper is built, so a disabled component neither contributes a
root nor relaxes a dependency edge.

## Local jars

`component add-local`:

1. resolves the source path and bounds it (1 byte to 512 MiB, `.jar`, readable zip central
   directory);
2. hashes the bytes and derives `local.<sha256 prefix>` unless the caller supplied a `local.*` uid;
3. copies the jar atomically to `patches/<uid>-<file>.jar`;
4. records the instance-relative jar path and optional main class, tweaker and JVM tokens.

At launch the jar is added as a `LibraryEntry` with an absolute `LocalPath`. ReLib's classpath
builder uses that path directly; its install describer skips local entries because there is no
published address to fetch. A missing or escaping jar is refused before a process is assembled.
Local components are therefore instance-owned intent, not a download the repair plan can recreate.

## Commands and payloads

```text
rl minecraft component list [--instance INSTANCE]
rl minecraft component add UID COMPONENT-VERSION [--name NAME] [--order N] [--instance INSTANCE]
rl minecraft component add-local PATH [--uid local.ID] [--name NAME] [--order N]
    [--main-class CLASS] [--tweak-class CLASS] [--jvm-args TOKENS] [--instance INSTANCE]
rl minecraft component enable|disable UID [--instance INSTANCE]
rl minecraft component order UID N [--instance INSTANCE]
rl minecraft component remove UID [--instance INSTANCE]
```

`component list` and every mutation carry typed payloads:

- `MinecraftComponentListView` — the complete graph, including base game and loader rows;
- `MinecraftComponentChangeView` — the instance, action, changed component and resulting count.

`instance show` publishes a `components` fact (`none`, `N pinned`, or `N pinned (M disabled)`).

## Refusals and bounds

- Reserved base uids (`net.minecraft` and the five loader uids) cannot be pinned as extras.
- A metadata pin must be served by the active metadata source at the exact version.
- A component uid is unique per instance; adding an existing uid replaces its pin.
- Local uids must start with `local.`; source jars are bounded and path-checked.
- Local jar names are reduced to a safe file part; the final target is proven to stay under the
  instance storage root.
- Component order is bounded to `-1000..1000`.
- Tweakers, main classes and JVM tokens are length- and control-checked.

## Archive round trip

Instance export writes metadata pins as ordinary `mmc-pack.json` components. A local component adds
three fields understood by this launcher and ignored by launchers that do not know them:

```json
{
  "uid": "local.0123456789abcdef",
  "version": "sha256-0123456789abcdef",
  "localJar": "patches/local.0123456789abcdef-patch.jar",
  "mainClass": "example.Main",
  "tweakers": ["example.Tweaker"],
  "jvmArguments": ["-Dexample=1"]
}
```

The jar itself is archived as an ordinary file under `patches/`. Import validates the localJar path
and proves the archived file exists before recording the component. Loader-derived mapping
components are reported and re-derived rather than pinned.

Pack inspection keeps real non-loader pins as component roots; a pack import records them on the
target instance. Derived mapping components are still dropped.

## Boundaries

- No `patches/*.json` interpreter. A local component supports classpath, main class, tweaker and JVM
  arguments; arbitrary asset or launch-argument patches need a versioned schema.
- Local jars are not native-classifier sources. Native selection remains metadata/ReLib's job.
- A local jar is not content-addressed in the store, so deleting it is a user-visible missing-file
  refusal at launch rather than a repair step.
- There is no desktop component editor yet; the typed list and mutation payloads are the surface.

## Verification

The component paths are covered by:

```bash
dotnet test tests/Re.Eco.Minecraft.Tests/Re.Eco.Minecraft.Tests.csproj
dotnet test tests/Re.Module.Minecraft.Tests/Re.Module.Minecraft.Tests.csproj
dotnet test libs/ReLib/tests/ReLib.Engine.Tests/ReLib.Engine.Tests.csproj
dotnet test libs/ReLib/tests/ReLib.Mods.Import.Tests/ReLib.Mods.Import.Tests.csproj
cd rook-games && ./gate.sh --game minecraft
./rook/workspace/verify.sh --repo rook-games --allow-dirty
```

The hermetic tests cover pin override, dependency conflict removal, disabled roots, local profile
application, missing/escaping jars, command round trips, archive export/import and pack pin import.
The opt-in network smoke used a real `org.lwjgl3 3.3.6` pin and built a plan without a resolution
conflict; see `docs/live.md` for the separate real-client check.
