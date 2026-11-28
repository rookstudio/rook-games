using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Cli.Commands.Product;

/// <summary>Inspects a modpack without mutating an instance.</summary>
[Command("re.product/minecraft.pack.inspect", Summary = "Inspect a modpack",
    Examples = new[] { "rl minecraft pack inspect modpack.mrpack" })]
public sealed class PackInspectCommand(IPackOperations service)
    : ProductCommand<IPackOperations, PackInspectInput>(service, "pack.inspect");

/// <summary>Input for modpack inspection. A CurseForge pack reads its files' metadata from the
/// CurseForge API, so inspecting one is gated by the same source consent an install is; an offline
/// format ignores the flag.</summary>
public sealed record PackInspectInput(
    [property: Argument("file", help: "Path to the modpack archive (.mrpack, CurseForge .zip or Prism).", Control = ParamControl.File)]
    string File,
    [property: Option("--allow-sources", help:
        "Allow the network reads a CurseForge pack needs to resolve its files, by host prefix or "
        + "'all'. Offline formats ignore it.", Effect = ParamEffect.Network)]
    string? AllowSources = null);

/// <summary>Imports a modpack through staged desired-state activation.</summary>
[Command("re.product/minecraft.pack.import", Summary = "Import a modpack",
    Execution = CommandExecution.LongRunning,
    Preflight = "re.product/minecraft.pack.inspect",
    Description =
        "Import a modpack archive into a new or existing instance. Network fetches are refused unless --allow-sources permits them.",
    Examples = new[] { "rl minecraft pack import modpack.mrpack", "rl minecraft pack import modpack.mrpack --instance MyPack" })]
public sealed class PackImportCommand(IPackOperations service)
    : ProductCommand<IPackOperations, PackImportInput>(service, "pack.import");

/// <summary>Input for modpack import.</summary>
public sealed record PackImportInput(
    [property: Argument("file", help: "Path to the modpack archive to import.", Control = ParamControl.File)] string File,
    [property: Option("--instance", help:
        "Instance to import into (name or id); defaults to the selected instance."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null,
    [property: Option("--allow-sources", help:
        "Allow network downloads for the pack's declared files, by host prefix or 'all'. Downloads "
        + "are refused without consent.", Effect = ParamEffect.Network)]
    string? AllowSources = null,
    [property: Flag("--replace", help:
        "Allow an override to overwrite a file already on disk; without it such a clash is refused.",
        Effect = ParamEffect.Write)]
    bool Replace = false,
    [property: Flag("--allow-user-data", help:
        "Allow the pack to place files under user-owned data paths (e.g. saves, options).")]
    bool AllowUserData = false,
    [property: Flag("--background", help:
        "Run the download-heavy apply in the daemon so it survives this command exiting; requires a "
        + "running daemon (rl daemon start). Overrides are staged locally first. Without --json the "
        + "command attaches a live view.")]
    bool Background = false);

/// <summary>Exports an instance as a deterministic modpack.</summary>
[Command("re.product/minecraft.pack.export", Summary = "Export an instance as a modpack",
    Execution = CommandExecution.LongRunning,
    Description =
        "Export an instance as a modpack archive. Pick the format with --format: mrpack, prism or curseforge.",
    Examples = new[] { "rl minecraft pack export MyPack MyPack.mrpack", "rl minecraft pack export MyPack MyPack.zip --format curseforge" })]
public sealed class PackExportCommand(IPackOperations service)
    : ProductCommand<IPackOperations, PackExportInput>(service, "pack.export");

/// <summary>Input for modpack export. <c>--format</c> selects the output format (mrpack, prism or
/// curseforge); it defaults to mrpack, the most portable.</summary>
public sealed record PackExportInput(
    [property: Argument("instance", help: "The instance to export (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance,
    [property: Argument("file", help: "Path to write the exported modpack archive to.", Control = ParamControl.File)] string File,
    [property: Option("--format", help:
        "Output format: mrpack (default, most portable), prism or curseforge.")]
    PackExportFormat? Format = null);

/// <summary>Adds all pack commands to a plugin.</summary>
public static class PackCommandRegistration
{
    /// <summary>Registers the read-only command backed by currently available operations.</summary>
    public static void AddAvailablePackCommands(this IPluginBuilder builder) =>
        builder.AddCommand<PackInspectCommand, PackInspectInput, ProductCommandResult>();

    /// <summary>Registers the complete pack contract, including staged import and export.</summary>
    public static void AddPackCommands(this IPluginBuilder builder)
    {
        builder.AddAvailablePackCommands();
        builder.AddCommand<PackImportCommand, PackImportInput, ProductCommandResult>();
        builder.AddCommand<PackExportCommand, PackExportInput, ProductCommandResult>();
    }
}
