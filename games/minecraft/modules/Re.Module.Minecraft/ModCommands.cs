using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Module.Minecraft;

/// <summary>Searches compatible mods.</summary>
[Command("re.product/minecraft.mod.search", Summary = "Search compatible mods",
    PayloadType = "LauncherModSearchResult",
    Examples = new[] { "rl minecraft mod search sodium --instance MyPack" })]
public sealed class ModSearchCommand(IModOperations service)
    : ProductCommand<IModOperations, ModSearchInput>(service, "mod.search");

/// <summary>Input for mod search.</summary>
public sealed record ModSearchInput(
    [property: Argument("query", help: "Text to search for, e.g. a mod name or keyword.")]
    string Query,
    [property: Option("--instance", help:
        "Instance whose game version and loader filter the results (name or id); defaults to the "
        + "selected instance."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

/// <summary>Adds a mod to an instance's desired state.</summary>
[Command("re.product/minecraft.mod.add", Summary = "Add a mod to an instance",
    Examples = new[] { "rl minecraft mod add MyPack sodium", "rl minecraft mod add MyPack curseforge:238222", "rl minecraft mod add MyPack fabric-api --mod-version <version-id>" })]
public sealed class ModAddCommand(IModOperations service)
    : ProductCommand<IModOperations, ModAddInput>(service, "mod.add");

/// <summary>Input for adding a mod.</summary>
public sealed record ModAddInput(
    [property: Argument("instance", help: "The instance to add the mod to (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance,
    [property: Argument("mod", help: "The mod to add: a Modrinth id or slug, or provider:project such as curseforge:238222.")] string Mod,
    [property: Option("--mod-version", help:
        "Pin a specific provider version-file id or version number; defaults to the newest "
        + "compatible one. The pin survives enable/disable until an explicit update.")]
    string? Version = null,
    [property: Option("--allow-sources", help:
        "Allow network downloads from these comma-separated host prefixes, or 'all'. Downloads are "
        + "refused without consent.", Effect = ParamEffect.Network)]
    string? AllowSources = null,
    [property: Flag("--background", help:
        "Run the apply in the daemon so it survives this command exiting; requires a running daemon "
        + "(rl daemon start). Without --json the command attaches a live view.")]
    bool Background = false);

/// <summary>Lists mods in an instance.</summary>
[Command("re.product/minecraft.mod.list", Summary = "List instance mods",
    PayloadType = "LauncherModList",
    Examples = new[] { "rl minecraft mod list MyPack" })]
public sealed class ModListCommand(IModOperations service)
    : ProductCommand<IModOperations, ModListInput>(service, "mod.list");

/// <summary>Input for mod listing.</summary>
public sealed record ModListInput(
    [property: Argument("instance", help: "The instance whose mods to list (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance);

/// <summary>Enables a mod in desired state.</summary>
[Command("re.product/minecraft.mod.enable", Summary = "Enable an instance mod",
    Examples = new[] { "rl minecraft mod enable MyPack sodium" })]
public sealed class ModEnableProductCommand(IModOperations service)
    : ProductCommand<IModOperations, ModEnableProductInput>(service, "mod.enable");

/// <summary>Input for enabling a mod.</summary>
public sealed record ModEnableProductInput(
    [property: Argument("instance", help: "The instance holding the mod (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance,
    [property: Argument("mod", help: "The mod to enable (id or slug; Tab-completes)."),
        Completer(typeof(InstalledModCompleter), Dependencies = new[] { "instance" })]
    string Mod,
    [property: Option("--allow-sources", help:
        "Allow network downloads from these comma-separated host prefixes, or 'all'. Downloads are "
        + "refused without consent.", Effect = ParamEffect.Network)]
    string? AllowSources = null,
    [property: Flag("--background", help:
        "Run the apply in the daemon so it survives this command exiting; requires a running daemon "
        + "(rl daemon start). Without --json the command attaches a live view.")]
    bool Background = false);

/// <summary>Disables a mod in desired state.</summary>
[Command("re.product/minecraft.mod.disable", Summary = "Disable an instance mod",
    Examples = new[] { "rl minecraft mod disable MyPack sodium" })]
public sealed class ModDisableCommand(IModOperations service)
    : ProductCommand<IModOperations, ModDisableInput>(service, "mod.disable");

/// <summary>Input for disabling a mod.</summary>
public sealed record ModDisableInput(
    [property: Argument("instance", help: "The instance holding the mod (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance,
    [property: Argument("mod", help: "The mod to disable (id or slug; Tab-completes)."),
        Completer(typeof(InstalledModCompleter), Dependencies = new[] { "instance" })]
    string Mod,
    [property: Option("--allow-sources", help:
        "Allow network downloads from these comma-separated host prefixes, or 'all'. Downloads are "
        + "refused without consent.", Effect = ParamEffect.Network)]
    string? AllowSources = null,
    [property: Flag("--background", help:
        "Run the apply in the daemon so it survives this command exiting; requires a running daemon "
        + "(rl daemon start). Without --json the command attaches a live view.")]
    bool Background = false);

/// <summary>Removes a mod from desired state.</summary>
[Command("re.product/minecraft.mod.remove", Summary = "Remove an instance mod",
    Examples = new[] { "rl minecraft mod remove MyPack sodium" })]
public sealed class ModRemoveCommand(IModOperations service)
    : ProductCommand<IModOperations, ModRemoveInput>(service, "mod.remove");

/// <summary>Input for removing a mod.</summary>
public sealed record ModRemoveInput(
    [property: Argument("instance", help: "The instance to remove the mod from (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance,
    [property: Argument("mod", help: "The mod to remove (id or slug; Tab-completes)."),
        Completer(typeof(InstalledModCompleter), Dependencies = new[] { "instance" })]
    string Mod,
    [property: Option("--allow-sources", help:
        "Allow network downloads from these comma-separated host prefixes, or 'all'. Downloads are "
        + "refused without consent.", Effect = ParamEffect.Network)]
    string? AllowSources = null,
    [property: Flag("--background", help:
        "Run the apply in the daemon so it survives this command exiting; requires a running daemon "
        + "(rl daemon start). Without --json the command attaches a live view.")]
    bool Background = false);

/// <summary>Updates one mod or all mods in desired state.</summary>
[Command("re.product/minecraft.mod.update", Summary = "Update instance mods",
    Examples = new[] { "rl minecraft mod update MyPack", "rl minecraft mod update MyPack --mod sodium" })]
public sealed class ModUpdateCommand(IModOperations service)
    : ProductCommand<IModOperations, ModUpdateInput>(service, "mod.update");

/// <summary>Input for updating mods.</summary>
public sealed record ModUpdateInput(
    [property: Argument("instance", help: "The instance whose mods to update (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance,
    [property: Option("--mod", help:
        "A single mod to update (id or slug); omit to update every mod on the instance."),
        Completer(typeof(InstalledModCompleter), Dependencies = new[] { "instance" })]
    string? Mod = null,
    [property: Option("--allow-sources", help:
        "Allow network downloads from these comma-separated host prefixes, or 'all'. Downloads are "
        + "refused without consent.", Effect = ParamEffect.Network)]
    string? AllowSources = null,
    [property: Flag("--background", help:
        "Run the apply in the daemon so it survives this command exiting; requires a running daemon "
        + "(rl daemon start). Without --json the command attaches a live view.")]
    bool Background = false);
