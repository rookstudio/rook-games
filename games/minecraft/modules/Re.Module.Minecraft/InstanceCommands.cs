using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Module.Minecraft;

/// <summary>Creates a named Minecraft instance.</summary>
[Payload(typeof(LauncherInstanceView))]
[Command("re.product/minecraft.instance.create", Summary = "Create a named Minecraft instance",
    Examples = new[] { "rl minecraft instance create MyPack --game-version 1.20.1", "rl minecraft instance create Fabric120 --game-version 1.20.1 --loader fabric --loader-version 0.15.11" })]
public sealed class InstanceCreateCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceCreateInput>(service, "instance.create");

/// <summary>Input for creating an instance.</summary>
public sealed record InstanceCreateInput(
    [property: Argument("name", help: "A name for the new instance.")] string Name,
    [property: Option("--game-version", required: true, help:
        "Minecraft version to install, e.g. 1.20.1.")]
    string Version,
    [property: Option("--loader", help:
        "Mod loader: fabric, quilt, forge, neoforge or liteloader. Omit for vanilla.")]
    LoaderKind? Loader = null,
    [property: Option("--loader-version", help:
        "Loader version to install; required whenever --loader is given.")]
    string? LoaderVersion = null,
    [property: Option("--account", help:
        "Account to bind as this instance's default (id or username)."),
        Completer(typeof(AccountCompleter))]
    string? Account = null,
    [property: Option("--group", help: "Group label for the instance list.")]
    string? Group = null,
    [property: Option("--notes", help: "Free-form notes shown with the instance.")]
    string? Notes = null,
    [property: Option("--min-memory", help:
        "Minimum JVM heap in MiB; omitted inherits the per-game default.")]
    int? MinMemoryMiB = null,
    [property: Option("--max-memory", help:
        "Maximum JVM heap in MiB; omitted inherits the per-game default.")]
    int? MaxMemoryMiB = null,
    [property: Option("--width", help:
        "Game window width in pixels; omitted inherits the per-game default.")]
    int? Width = null,
    [property: Option("--height", help:
        "Game window height in pixels; omitted inherits the per-game default.")]
    int? Height = null,
    [property: Flag("--fullscreen", help: "Start the game fullscreen.")]
    bool Fullscreen = false,
    [property: Flag("--windowed", help: "Start the game windowed, overriding a fullscreen default.")]
    bool Windowed = false,
    [property: Option("--jvm-args", help:
        "Whitespace-separated JVM argument tokens; omitted inherits the per-game default.")]
    string? JvmArgs = null,
    [property: Option("--java", help:
        "Java policy: automatic, managed, or an absolute Java executable; omitted inherits the "
        + "per-game default."),
        Completer(typeof(JavaRuntimeCompleter))]
    string? Java = null);

/// <summary>Lists named instances.</summary>
[Payload(typeof(LauncherInstanceList))]
[Command("re.product/minecraft.instance.list", Summary = "List Minecraft instances",
    Examples = new[] { "rl minecraft instance list" })]
public sealed class InstanceListCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceListInput>(service, "instance.list");

/// <summary>Input for instance listing. A group filter keeps only that group; an empty value keeps
/// only ungrouped instances.</summary>
public sealed record InstanceListInput(
    [property: Option("--group", help:
        "Only instances in this group; an empty value lists ungrouped instances.")]
    string? Group = null);

/// <summary>Shows a named instance.</summary>
[Payload(typeof(LauncherInstanceView))]
[Command("re.product/minecraft.instance.show", Summary = "Show a Minecraft instance",
    Examples = new[] { "rl minecraft instance show MyPack" })]
public sealed class InstanceShowCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceShowInput>(service, "instance.show");

/// <summary>Input for showing an instance.</summary>
public sealed record InstanceShowInput(
    [property: Argument("instance", help: "The instance to show (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance);

/// <summary>Selects the instance used by default.</summary>
[Payload(typeof(LauncherInstanceView))]
[Command("re.product/minecraft.instance.use", Summary = "Select the default Minecraft instance",
    Examples = new[] { "rl minecraft instance use MyPack" })]
public sealed class InstanceUseCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceUseInput>(service, "instance.use");

/// <summary>Input for selecting an instance.</summary>
public sealed record InstanceUseInput(
    [property: Argument("instance", help: "The instance to make the default (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance);

/// <summary>Renames a named instance.</summary>
[Payload(typeof(LauncherInstanceView))]
[Command("re.product/minecraft.instance.rename", Summary = "Rename a Minecraft instance",
    Examples = new[] { "rl minecraft instance rename MyPack BetterName" })]
public sealed class InstanceRenameCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceRenameInput>(service, "instance.rename");

/// <summary>Input for renaming an instance.</summary>
public sealed record InstanceRenameInput(
    [property: Argument("instance", help: "The instance to rename (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance,
    [property: Argument("name", help: "The new name.")] string Name);

/// <summary>Deletes a named instance.</summary>
[Command("re.product/minecraft.instance.delete", Summary = "Delete a Minecraft instance",
    Description =
        "Permanently delete an instance and its files. Refuses to run without --yes.",
    Examples = new[] { "rl minecraft instance delete MyPack --yes" })]
public sealed class InstanceDeleteCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceDeleteInput>(service, "instance.delete");

/// <summary>Input for deleting an instance.</summary>
public sealed record InstanceDeleteInput(
    [property: Argument("instance", help: "The instance to delete (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance,
    [property: Flag("--yes", help: "Confirm the deletion; the command refuses to delete without it.",
        Effect = ParamEffect.Delete)]
    bool Confirmed);

/// <summary>Builds an instance operation plan without applying effects.</summary>
[Payload(typeof(LauncherInstallPlanView))]
[Command("re.product/minecraft.instance.plan", Summary = "Show the changes needed by an instance",
    Examples = new[] { "rl minecraft instance plan MyPack" })]
public sealed class InstancePlanCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstancePlanInput>(service, "instance.plan");

/// <summary>Input for planning an instance.</summary>
public sealed record InstancePlanInput(
    [property: Argument("instance", help: "The instance to plan (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance);

/// <summary>Installs or updates an instance from its desired state.</summary>
[Payload(typeof(LauncherInstallResult))]
[Command("re.product/minecraft.instance.install", Summary = "Install a Minecraft instance",
    Execution = CommandExecution.LongRunning,
    Preflight = "re.product/minecraft.instance.plan",
    Description =
        "Download and assemble everything an instance needs to run. Minecraft game files may only "
        + "be downloaded for a selected Microsoft account that owns Minecraft: Java Edition; "
        + "--demo permits the official account-free demo instead. Network fetches are refused "
        + "unless --allow-sources permits them.",
    Examples = new[]
    {
        "rl minecraft instance install MyPack",
        "rl minecraft instance install MyPack --allow-sources all",
        "rl minecraft instance install MyPack --demo --allow-sources all",
    })]
public sealed class InstanceInstallCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceInstallInput>(service, "instance.install");

/// <summary>Input for installing an instance.</summary>
public sealed record InstanceInstallInput(
    [property: Argument("instance", help: "The instance to install (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance,
    [property: Option("--allow-sources", help:
        "Allow network downloads from these comma-separated host prefixes, or 'all'. Downloads are "
        + "refused without consent.", Effect = ParamEffect.Network)]
    string? AllowSources = null,
    [property: Flag("--demo", help:
        "Permit the account-free official demo when no Microsoft account that owns Minecraft: "
        + "Java Edition is selected. The same client files are installed and launched with "
        + "--demo.")]
    bool Demo = false,
    [property: Flag("--background", help:
        "Run the install in the daemon so it survives this command exiting; requires a running "
        + "daemon (rl daemon start). Without --json the command attaches a live view. A demo "
        + "install cannot run in the daemon.")]
    bool Background = false);

/// <summary>Launches a named instance through the application launch pipeline.</summary>
[Payload(typeof(LauncherLaunchResult))]
[Command("re.product/minecraft.instance.launch", Summary = "Launch a Minecraft instance",
    Execution = CommandExecution.LongRunning,
    Description =
        "Launch an instance. By default this only previews the launch plan; pass --allow-launch to "
        + "actually start the game. An offline account cannot start the game; --offline needs a "
        + "selected Microsoft account that owns Minecraft: Java Edition, and --demo starts the "
        + "official account-free demo.",
    Examples = new[]
    {
        "rl minecraft instance launch MyPack",
        "rl minecraft instance launch MyPack --allow-launch",
        "rl minecraft instance launch MyPack --demo --allow-launch",
    })]
public sealed class InstanceLaunchCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceLaunchInput>(service, "instance.launch");

/// <summary>Input for launching an instance.</summary>
public sealed record InstanceLaunchInput(
    [property: Argument("instance", help: "The instance to launch (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance,
    [property: Option("--account", help:
        "Account to play as for this launch (id or username); defaults to the instance or global "
        + "default. A Microsoft account that owns the game is required for --offline."),
        Completer(typeof(AccountCompleter))]
    string? Account = null,
    [property: Flag("--allow-launch", help:
        "Actually start the game process; without it the command previews the launch without "
        + "starting it.", Effect = ParamEffect.Process)]
    bool AllowLaunch = false,
    [property: Flag("--offline", help:
        "Play without an online session: a licensed Microsoft account is used only for its name "
        + "and the game runs under the offline identity. An offline account is refused. Does not "
        + "change the account or the instance.")]
    bool Offline = false,
    [property: Flag("--demo", help:
        "Start the official account-free demo. No account or session is used; the game runs in "
        + "demo mode and cannot play online.")]
    bool Demo = false,
    [property: Option("--demo-name", help:
        "Local player name for --demo; 3-16 ASCII letters, digits or underscores. Defaults to "
        + "Player.")]
    string? DemoName = null,
    [property: Option("--server", help:
        "Server address to join for this launch only; never changes the instance's saved launch "
        + "settings.")]
    string? Server = null,
    [property: Option("--port", help:
        "Port paired with --server (default 25565) for this launch only.")]
    int? Port = null,
    [property: Flag("--detach", help:
        "Return as soon as the process starts and keep the session durable in the daemon. "
        + "Refused when the instance declares a post-exit hook.")]
    bool Detach = false);

/// <summary>Repairs managed state without overwriting user-owned data.</summary>
[Payload(typeof(LauncherInstallResult))]
[Command("re.product/minecraft.instance.repair", Summary = "Repair a Minecraft instance",
    Execution = CommandExecution.LongRunning,
    Preflight = "re.product/minecraft.instance.plan",
    Description =
        "Re-verify an instance and restore anything missing or corrupt. Minecraft game files may "
        + "only be downloaded for a selected Microsoft account that owns Minecraft: Java Edition; "
        + "--demo permits the official account-free demo. Network fetches are refused unless "
        + "--allow-sources permits them.",
    Examples = new[]
    {
        "rl minecraft instance repair MyPack --allow-sources all",
        "rl minecraft instance repair MyPack --demo --allow-sources all",
    })]
public sealed class InstanceRepairCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceRepairInput>(service, "instance.repair");

/// <summary>Input for repairing an instance.</summary>
public sealed record InstanceRepairInput(
    [property: Argument("instance", help: "The instance to repair (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance,
    [property: Option("--allow-sources", help:
        "Allow network downloads from these comma-separated host prefixes, or 'all'. Downloads are "
        + "refused without consent.", Effect = ParamEffect.Network)]
    string? AllowSources = null,
    [property: Flag("--demo", help:
        "Permit the account-free official demo when no Microsoft account that owns Minecraft: "
        + "Java Edition is selected.")]
    bool Demo = false,
    [property: Flag("--background", help:
        "Run the repair in the daemon so it survives this command exiting; requires a running "
        + "daemon (rl daemon start). Without --json the command attaches a live view. A demo "
        + "repair cannot run in the daemon.")]
    bool Background = false);

/// <summary>Changes the Minecraft version or loader an instance pins.</summary>
[Payload(typeof(LauncherInstanceView))]
[Command("re.product/minecraft.instance.set-version", Summary = "Change an instance's Minecraft version",
    Description =
        "Change the game version and optionally the loader of an existing instance. User data, "
        + "launch settings and the storage root stay in place; the install seal is cleared, so run "
        + "'instance plan' and 'instance install' before launching.",
    Examples = new[]
    {
        "rl minecraft instance set-version MyPack --game-version 1.21.1",
        "rl minecraft instance set-version MyPack --game-version 1.21.1 --loader fabric --loader-version 0.16.9",
        "rl minecraft instance set-version MyPack --game-version 1.21.1 --vanilla",
    })]
internal sealed class InstanceSetVersionCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceSetVersionInput>(service, "instance.set-version");

/// <summary>Input for changing the pinned game version. A null loader keeps the current loader;
/// <c>--vanilla</c> clears it. A loader family always needs its exact version, as on create.</summary>
public sealed record InstanceSetVersionInput(
    [property: Argument("instance", help: "The instance to change (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance,
    [property: Option("--game-version", required: true, help:
        "The Minecraft version to pin, e.g. 1.21.1.")]
    string Version,
    [property: Option("--loader", help:
        "New loader family: fabric, quilt, forge, neoforge or liteloader. Omit to keep the current one.")]
    LoaderKind? Loader = null,
    [property: Option("--loader-version", help: "Loader version; required with --loader.")]
    string? LoaderVersion = null,
    [property: Flag("--vanilla", help: "Remove the loader and pin a vanilla instance.")]
    bool Vanilla = false);

/// <summary>Updates a loader to the newest release compatible with the instance's Minecraft
/// version.</summary>
[Payload(typeof(LauncherInstanceView))]
[Command("re.product/minecraft.instance.update-loader",
    Summary = "Update an instance's mod loader",
    Description =
        "Move a modded instance to the newest loader release compatible with its pinned Minecraft "
        + "version, or to an exact --loader-version. The game version, user data and launch settings "
        + "stay put; the install seal is cleared, so run 'instance install' before launching.",
    Examples = new[]
    {
        "rl minecraft instance update-loader Fabric120",
        "rl minecraft instance update-loader Fabric120 --loader-version 0.16.5",
    })]
internal sealed class InstanceUpdateLoaderCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceUpdateLoaderInput>(
        service, "instance.update-loader");

/// <summary>Input for updating a loader. An omitted version resolves the newest compatible release
/// from the version catalog; an explicit version is used as given and proved by install.</summary>
public sealed record InstanceUpdateLoaderInput(
    [property: Argument("instance", help: "The modded instance to update (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance,
    [property: Option("--loader-version", help:
        "Pin this exact loader version instead of resolving the newest compatible one.")]
    string? LoaderVersion = null);

/// <summary>Configures an instance's launch settings — memory, window size, fullscreen and the
/// server to auto-join — without touching its game version, loader or account.</summary>
[Payload(typeof(LauncherInstanceView))]
[Command("re.product/minecraft.instance.configure", Summary = "Configure instance launch settings",
    Examples = new[] { "rl minecraft instance configure MyPack --max-memory 4096", "rl minecraft instance configure MyPack --width 1280 --height 720 --fullscreen" })]
public sealed class InstanceConfigureCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceConfigureInput>(service, "instance.configure");

/// <summary>Input for configuring launch settings. Every value is optional and leaves the current
/// setting untouched when omitted, so a change to one knob does not reset the others. Memory is in
/// MiB and the window in pixels; <c>--fullscreen</c> and <c>--windowed</c> set the mode explicitly,
/// and an empty <c>--server</c> clears the auto-join address. <c>--jvm-args</c> is a whitespace-
/// separated list of whole JVM argument tokens and <c>--env</c> a comma-separated list of
/// <c>NAME=VALUE</c> pairs; each replaces the whole set, and an empty string clears it. Because the
/// CLI has no repeatable option, values passed through <c>--env</c> cannot themselves contain a
/// comma. <c>--pre-launch</c> and <c>--post-exit</c> set shell commands run around the game as
/// declared, journalled kernel steps; an empty string clears the hook.</summary>
public sealed record InstanceConfigureInput(
    [property: Argument("instance", help: "The instance to configure (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance,
    [property: Option("--min-memory", help: "Minimum JVM heap in MiB (-Xms).")] int? MinMemoryMiB = null,
    [property: Option("--max-memory", help: "Maximum JVM heap in MiB (-Xmx).")] int? MaxMemoryMiB = null,
    [property: Option("--width", help: "Game window width in pixels.")] int? Width = null,
    [property: Option("--height", help: "Game window height in pixels.")] int? Height = null,
    [property: Option("--server", help:
        "Server address to auto-join on launch; an empty value clears it. Mutually exclusive "
        + "with --quick-play-world.")]
    string? Server = null,
    [property: Option("--port", help: "Port of the auto-join server (default 25565).")] int? Port = null,
    [property: Option("--quick-play-world", help:
        "World folder to open on launch through Quick Play (1.20+); an empty value clears it. "
        + "Mutually exclusive with --server.")]
    string? QuickPlayWorld = null,
    [property: Flag("--fullscreen", help: "Start the game in fullscreen.")] bool Fullscreen = false,
    [property: Flag("--windowed", help: "Start the game windowed.")] bool Windowed = false,
    [property: Option("--jvm-args", help:
        "Whitespace-separated JVM argument tokens; replaces the whole set, empty clears it.")]
    string? JvmArgs = null,
    [property: Option("--env", help:
        "Comma-separated NAME=VALUE environment pairs; replaces the whole set, empty clears it. "
        + "Values cannot contain a comma.")]
    string? Env = null,
    [property: Option("--pre-launch", help:
        "Shell command run before the game as a journalled step; empty clears the hook.")]
    string? PreLaunch = null,
    [property: Option("--post-exit", help:
        "Shell command run after the game exits as a journalled step; empty clears the hook.")]
    string? PostExit = null,
    [property: Option("--group", help:
        "Instance group label; an empty value clears it.")]
    string? Group = null,
    [property: Option("--notes", help:
        "Free-form instance notes; an empty value clears them.")]
    string? Notes = null);

/// <summary>Lists the groups the local instance set uses.</summary>
[Command("re.product/minecraft.instance.group.list", Summary = "List instance groups",
    Examples = new[] { "rl minecraft instance group list" })]
internal sealed class InstanceGroupListCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceGroupListInput>(service, "instance.group.list");

/// <summary>Input for listing groups; it takes none.</summary>
public sealed record InstanceGroupListInput();

/// <summary>Assigns an instance to a group.</summary>
[Command("re.product/minecraft.instance.group.assign", Summary = "Assign an instance to a group",
    Examples = new[] { "rl minecraft instance group assign MyPack Survival" })]
internal sealed class InstanceGroupAssignCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceGroupAssignInput>(service, "instance.group.assign");

/// <summary>Input for assigning a group. An empty group clears the label.</summary>
public sealed record InstanceGroupAssignInput(
    [property: Argument("instance", help: "The instance to change (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance,
    [property: Argument("group", help: "The group label; empty clears it.")]
    string Group);

/// <summary>Clears an instance's group label.</summary>
[Command("re.product/minecraft.instance.group.clear", Summary = "Clear an instance's group",
    Examples = new[] { "rl minecraft instance group clear MyPack" })]
internal sealed class InstanceGroupClearCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceGroupClearInput>(service, "instance.group.clear");

/// <summary>Input for clearing a group label.</summary>
public sealed record InstanceGroupClearInput(
    [property: Argument("instance", help: "The instance to change (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance);

/// <summary>Renames a group, moving every instance that uses it.</summary>
[Command("re.product/minecraft.instance.group.rename", Summary = "Rename an instance group",
    Description =
        "Rename a group label across every instance that uses it. Renaming onto an existing group "
        + "merges the two labels; no files move.",
    Examples = new[] { "rl minecraft instance group rename Survival Vanilla+" })]
internal sealed class InstanceGroupRenameCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceGroupRenameInput>(service, "instance.group.rename");

/// <summary>Input for renaming a group.</summary>
public sealed record InstanceGroupRenameInput(
    [property: Argument("from", help: "The group label to rename.")] string From,
    [property: Argument("to", help: "The new group label.")] string To);

/// <summary>Sets an instance's notes.</summary>
[Command("re.product/minecraft.instance.note.set", Summary = "Set instance notes",
    Examples = new[] { "rl minecraft instance note set MyPack \"keep this world on 1.20.1\"" })]
internal sealed class InstanceNoteSetCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceNoteSetInput>(service, "instance.note.set");

/// <summary>Input for setting notes. A blank value clears them.</summary>
public sealed record InstanceNoteSetInput(
    [property: Argument("instance", help: "The instance to change (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance,
    [property: Argument("text", help: "Free-form note text.")] string Text);

/// <summary>Clears an instance's notes.</summary>
[Command("re.product/minecraft.instance.note.clear", Summary = "Clear instance notes",
    Examples = new[] { "rl minecraft instance note clear MyPack" })]
internal sealed class InstanceNoteClearCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceNoteClearInput>(service, "instance.note.clear");

/// <summary>Input for clearing notes.</summary>
public sealed record InstanceNoteClearInput(
    [property: Argument("instance", help: "The instance to change (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance);
