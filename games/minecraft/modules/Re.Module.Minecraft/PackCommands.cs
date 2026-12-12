using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Module.Minecraft;

/// <summary>Inspects a modpack without mutating an instance.</summary>
[Command("re.product/minecraft.pack.inspect", Summary = "Inspect a modpack",
    PayloadType = "LauncherPackView",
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
    PayloadType = "LauncherPackImportView",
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
    PayloadType = "LauncherPackExportView",
    Execution = CommandExecution.LongRunning,
    Description =
        "Export an instance as a modpack archive. Pick the format with --format: mrpack, prism or "
        + "curseforge. An existing export path is refused unless --replace permits the overwrite.",
    Examples = new[] { "rl minecraft pack export MyPack MyPack.mrpack", "rl minecraft pack export MyPack MyPack.zip --format curseforge", "rl minecraft pack export MyPack MyPack.mrpack --replace" })]
public sealed class PackExportCommand(IPackOperations service)
    : ProductCommand<IPackOperations, PackExportInput>(service, "pack.export");

/// <summary>Searches a modpack catalogue.</summary>
[Command("re.product/minecraft.pack.search", Summary = "Search modpacks",
    PayloadType = "MinecraftPackSearchView",
    Description =
        "Search a modpack catalogue for packs to install. The search reads the catalogue over the "
        + "network, so it is refused without --allow-sources. --provider picks Modrinth (default) or "
        + "CurseForge, which needs RELIB_CURSEFORGE_API_KEY. A game version or loader narrows the "
        + "results to packs that publish a matching version.",
    Examples = new[] { "rl minecraft pack search better mc --allow-sources all", "rl minecraft pack search create --minecraft 1.20.1 --loader fabric --allow-sources all", "rl minecraft pack search better mc --provider curseforge --allow-sources all" })]
public sealed class PackSearchCommand(IPackOperations service)
    : ProductCommand<IPackOperations, PackSearchInput>(service, "pack.search");

/// <summary>Input for modpack search.</summary>
public sealed record PackSearchInput(
    [property: Argument("query", help: "Text to search for, e.g. a pack name or keyword.")]
    string Query,
    [property: Option("--limit", help: "Maximum hits to return (default 20, max 50).")] int? Limit = null,
    [property: Option("--minecraft", help: "Only packs with a version for this Minecraft release.")]
    string? Minecraft = null,
    [property: Option("--loader", help: "Only packs with a version for this loader.")]
    LoaderKind? Loader = null,
    [property: Option("--provider", help:
        "Pack catalogue to search: modrinth (default) or curseforge. CurseForge needs "
        + "RELIB_CURSEFORGE_API_KEY.")]
    PackProvider? Provider = null,
    [property: Option("--allow-sources", help:
        "Allow the catalogue read, by host prefix or 'all'. The search is refused without consent.",
        Effect = ParamEffect.Network)]
    string? AllowSources = null);

/// <summary>Installs a modpack directly from a catalogue.</summary>
[Command("re.product/minecraft.pack.install", Summary = "Install a modpack",
    PayloadType = "LauncherPackImportView",
    Execution = CommandExecution.LongRunning,
    Description =
        "Resolve a modpack from Modrinth (default) or CurseForge, download its exact archive, "
        + "verify its published digest and import it through the same staged path as a local pack. "
        + "CurseForge needs RELIB_CURSEFORGE_API_KEY. Downloads are refused without --allow-sources.",
    Examples = new[] { "rl minecraft pack install better-mc --allow-sources all", "rl minecraft pack install create --version-id 1.20.1-forge-0.5.1 --instance Create120 --allow-sources all", "rl minecraft pack install 123456 --provider curseforge --allow-sources all" })]
public sealed class PackInstallCommand(IPackOperations service)
    : ProductCommand<IPackOperations, PackInstallInput>(service, "pack.install");

/// <summary>Input for installing a modpack by project.</summary>
public sealed record PackInstallInput(
    [property: Argument("project", help: "Modrinth project id or slug, or CurseForge numeric project id.")]
    string Project,
    [property: Option("--version-id", help:
        "A specific Modrinth version id/version number or CurseForge file id; defaults to the "
        + "newest compatible one.")]
    string? Version = null,
    [property: Option("--minecraft", help: "Only consider versions for this Minecraft release.")]
    string? Minecraft = null,
    [property: Option("--loader", help: "Only consider versions for this loader.")]
    LoaderKind? Loader = null,
    [property: Option("--provider", help:
        "Pack catalogue to install from: modrinth (default) or curseforge. CurseForge needs "
        + "RELIB_CURSEFORGE_API_KEY.")]
    PackProvider? Provider = null,
    [property: Option("--instance", help:
        "Instance to import into (name or id); a missing name creates an instance from the pack."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null,
    [property: Option("--allow-sources", help:
        "Allow the Modrinth catalogue and archive download, by host prefix or 'all'. Refused without "
        + "consent.", Effect = ParamEffect.Network)]
    string? AllowSources = null,
    [property: Flag("--replace", help:
        "Allow a pack override to overwrite a file already on disk; without it such a clash is "
        + "refused.", Effect = ParamEffect.Write)]
    bool Replace = false,
    [property: Flag("--allow-user-data", help:
        "Allow the pack to place files under user-owned data paths (e.g. saves, options).")]
    bool AllowUserData = false,
    [property: Flag("--background", help:
        "Run the download-heavy apply in the daemon so it survives this command exiting.")]
    bool Background = false);

/// <summary>Updates an instance to a newer version of the Modrinth modpack it was installed from.</summary>
[Command("re.product/minecraft.pack.update", Summary = "Update a Modrinth modpack instance",
    PayloadType = "LauncherPackImportView",
    Execution = CommandExecution.LongRunning,
    Description =
        "Resolve a newer compatible version of the Modrinth modpack the instance was installed "
        + "from, download it, and apply it through the same staged path as an import while keeping "
        + "user data (saves, config, screenshots, resource packs, shader packs, options, servers). "
        + "Downloads are refused without --allow-sources. Only an instance installed with "
        + "'pack install' records a Modrinth project to update from.",
    Examples = new[] { "rl minecraft pack update MyPack --allow-sources all --yes", "rl minecraft pack update MyPack --version-id 1.20.1-forge-0.5.1 --allow-sources all --yes" })]
public sealed class PackUpdateCommand(IPackOperations service)
    : ProductCommand<IPackOperations, PackUpdateInput>(service, "pack.update");

/// <summary>Input for updating a Modrinth-installed modpack instance.</summary>
public sealed record PackUpdateInput(
    [property: Argument("instance", help:
        "The instance to update (name or id; Tab-completes). It must carry provenance from a "
        + "Modrinth install."),
        Completer(typeof(InstanceCompleter))]
    string Instance,
    [property: Option("--version-id", help:
        "A specific Modrinth version id or version number; defaults to the newest compatible one.")]
    string? Version = null,
    [property: Option("--allow-sources", help:
        "Allow the Modrinth catalogue read and archive download, by host prefix or 'all'. Refused "
        + "without consent.", Effect = ParamEffect.Network)]
    string? AllowSources = null,
    [property: Flag("--yes", help:
        "Confirm that updating writes the instance; the command refuses without it.",
        Effect = ParamEffect.Write)]
    bool Confirmed = false);

/// <summary>Input for modpack export. <c>--format</c> selects the output format (mrpack, prism or
/// curseforge); it defaults to mrpack, the most portable.</summary>
public sealed record PackExportInput(
    [property: Argument("instance", help: "The instance to export (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance,
    [property: Argument("file", help: "Path to write the exported modpack archive to.", Control = ParamControl.File)] string File,
    [property: Option("--format", help:
        "Output format: mrpack (default, most portable), prism or curseforge.")]
    PackExportFormat? Format = null,
    [property: Flag("--replace", help: "Overwrite an existing file at the export path.",
        Effect = ParamEffect.Write)]
    bool Replace = false);
