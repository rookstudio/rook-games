using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Cli.Commands.Product;

/// <summary>Creates a named Minecraft instance.</summary>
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
    string? Account = null);

/// <summary>Lists named instances.</summary>
[Command("re.product/minecraft.instance.list", Summary = "List Minecraft instances",
    PayloadType = "LauncherInstanceListView",
    Examples = new[] { "rl minecraft instance list" })]
public sealed class InstanceListCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceListInput>(service, "instance.list");

/// <summary>Input for instance listing.</summary>
public sealed record InstanceListInput();

/// <summary>Shows a named instance.</summary>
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
[Command("re.product/minecraft.instance.install", Summary = "Install a Minecraft instance",
    Execution = CommandExecution.LongRunning,
    Preflight = "re.product/minecraft.instance.plan",
    Description =
        "Download and assemble everything an instance needs to run. Network fetches are refused unless --allow-sources permits them.",
    Examples = new[] { "rl minecraft instance install MyPack", "rl minecraft instance install MyPack --allow-sources all" })]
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
    [property: Flag("--background", help:
        "Run the install in the daemon so it survives this command exiting; requires a running "
        + "daemon (rl daemon start). Without --json the command attaches a live view.")]
    bool Background = false);

/// <summary>Launches a named instance through the application launch pipeline.</summary>
[Command("re.product/minecraft.instance.launch", Summary = "Launch a Minecraft instance",
    Execution = CommandExecution.LongRunning,
    Description =
        "Launch an instance. By default this only previews the launch plan; pass --allow-launch to actually start the game.",
    Examples = new[] { "rl minecraft instance launch MyPack", "rl minecraft instance launch MyPack --allow-launch" })]
public sealed class InstanceLaunchCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceLaunchInput>(service, "instance.launch");

/// <summary>Input for launching an instance.</summary>
public sealed record InstanceLaunchInput(
    [property: Argument("instance", help: "The instance to launch (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance,
    [property: Option("--account", help:
        "Account to play as for this launch (id or username); defaults to the instance or global "
        + "default."),
        Completer(typeof(AccountCompleter))]
    string? Account = null,
    [property: Flag("--allow-launch", help:
        "Actually start the game process; without it the command previews the launch without "
        + "starting it.", Effect = ParamEffect.Process)]
    bool AllowLaunch = false);

/// <summary>Repairs managed state without overwriting user-owned data.</summary>
[Command("re.product/minecraft.instance.repair", Summary = "Repair a Minecraft instance",
    Execution = CommandExecution.LongRunning,
    Preflight = "re.product/minecraft.instance.plan",
    Description =
        "Re-verify an instance and restore anything missing or corrupt. Network fetches are refused unless --allow-sources permits them.",
    Examples = new[] { "rl minecraft instance repair MyPack --allow-sources all" })]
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
    [property: Flag("--background", help:
        "Run the repair in the daemon so it survives this command exiting; requires a running "
        + "daemon (rl daemon start). Without --json the command attaches a live view.")]
    bool Background = false);

/// <summary>Configures an instance's launch settings — memory, window size, fullscreen and the
/// server to auto-join — without touching its game version, loader or account.</summary>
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
        "Server address to auto-join on launch; an empty value clears it.")]
    string? Server = null,
    [property: Option("--port", help: "Port of the auto-join server (default 25565).")] int? Port = null,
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
    string? PostExit = null);

/// <summary>Adds all instance commands to a plugin.</summary>
public static class InstanceCommandRegistration
{
    /// <summary>Registers instance commands.</summary>
    public static void AddInstanceCommands(this IPluginBuilder builder)
    {
        builder.AddCommand<InstanceCreateCommand, InstanceCreateInput, ProductCommandResult>();
        builder.AddCommand<InstanceListCommand, InstanceListInput, ProductCommandResult>();
        builder.AddCommand<InstanceShowCommand, InstanceShowInput, ProductCommandResult>();
        builder.AddCommand<InstanceUseCommand, InstanceUseInput, ProductCommandResult>();
        builder.AddCommand<InstanceRenameCommand, InstanceRenameInput, ProductCommandResult>();
        builder.AddCommand<InstanceDeleteCommand, InstanceDeleteInput, ProductCommandResult>();
        builder.AddCommand<InstancePlanCommand, InstancePlanInput, ProductCommandResult>();
        builder.AddCommand<InstanceInstallCommand, InstanceInstallInput, ProductCommandResult>();
        builder.AddCommand<InstanceLaunchCommand, InstanceLaunchInput, ProductCommandResult>();
        builder.AddCommand<InstanceRepairCommand, InstanceRepairInput, ProductCommandResult>();
        builder.AddCommand<InstanceConfigureCommand, InstanceConfigureInput, ProductCommandResult>();
    }
}
