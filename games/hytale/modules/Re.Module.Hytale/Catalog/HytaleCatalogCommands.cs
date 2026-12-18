using Re.Abi;
using Re.Eco.Hytale;
using Re.Contracts.Commands;
using Re.Module.Sdk;

namespace Re.Module.Hytale;

/// <summary>Hytale catalog and mod-install use cases exposed to the <c>rl hytale mods</c> surface.</summary>
public interface IHytaleCatalogOperations : IProductOperations;

/// <summary>Searches one Hytale catalog.</summary>
[Payload(typeof(HytaleCatalogSearch))]
[Command("re.product/hytale.mods.search", Summary = "Search Hytale mods",
    Execution = CommandExecution.ReadOnly,
    Examples = new[]
    {
        "rl hytale mods search",
        "rl hytale mods search --source curseforge --query voice",
    })]
public sealed class HytaleModsSearchCommand(IHytaleCatalogOperations service)
    : ProductCommand<IHytaleCatalogOperations, HytaleModsSearchInput>(
        service, "hytale.mods.search");

/// <summary>Input for a catalog search.</summary>
public sealed record HytaleModsSearchInput(
    [property: Argument("query", required: false, help:
        "Free-text search; absent lists what the catalog offers.")]
    string? Query = null,
    [property: Option("--source", help:
        "The catalog: modifold (default) or curseforge.")]
    string Source = HytaleCatalogSources.Modifold,
    [property: Option("--page", help: "One-based page number.")]
    int Page = 1,
    [property: Option("--limit", help: "Results per page, 1-100.")]
    int Limit = 20);

/// <summary>Shows one catalog project.</summary>
[Payload(typeof(HytaleCatalogProject))]
[Command("re.product/hytale.mods.info", Summary = "Show a Hytale mod",
    Execution = CommandExecution.ReadOnly,
    Examples = new[] { "rl hytale mods info modifold:example" })]
public sealed class HytaleModsInfoCommand(IHytaleCatalogOperations service)
    : ProductCommand<IHytaleCatalogOperations, HytaleModsInfoInput>(
        service, "hytale.mods.info");

/// <summary>Input for one project read.</summary>
public sealed record HytaleModsInfoInput(
    [property: Argument("project", help: "A source:project id or a plain project id.")]
    string Project,
    [property: Option("--source", help:
        "The catalog for a project without a source prefix.")]
    string? Source = null);

/// <summary>Lists the files a catalog project publishes.</summary>
[Payload(typeof(HytaleCatalogFileList))]
[Command("re.product/hytale.mods.files", Summary = "List Hytale mod files",
    Execution = CommandExecution.ReadOnly,
    Examples = new[] { "rl hytale mods files modifold:example" })]
public sealed class HytaleModsFilesCommand(IHytaleCatalogOperations service)
    : ProductCommand<IHytaleCatalogOperations, HytaleModsFilesInput>(
        service, "hytale.mods.files");

/// <summary>Input for a file listing.</summary>
public sealed record HytaleModsFilesInput(
    [property: Argument("project", help: "A source:project id or a plain project id.")]
    string Project,
    [property: Option("--source", help:
        "The catalog for a project without a source prefix.")]
    string? Source = null);

/// <summary>Previews an install closure without writing or downloading.</summary>
[Payload(typeof(HytaleModPlan))]
[Command("re.product/hytale.mods.plan", Summary = "Plan Hytale mods",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Resolves each selection to an exact compatible file, follows required dependencies and "
        + "prints any conflict. It never downloads, installs or writes.",
    Examples = new[]
    {
        "rl hytale mods plan --select modifold:example --instance Play",
        "rl hytale mods plan --select modifold:a,modifold:b@12345",
    })]
public sealed class HytaleModsPlanCommand(IHytaleCatalogOperations service)
    : ProductCommand<IHytaleCatalogOperations, HytaleModsPlanInput>(
        service, "hytale.mods.plan");

/// <summary>Input for a read-only install preview.</summary>
public sealed record HytaleModsPlanInput(
    [property: Option("--select", required: true, help:
        "Comma-separated source:project or source:project@file selections.")]
    string Select,
    [property: Option("--instance", help:
        "The instance id or name; defaults to the selected instance."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance = null);

/// <summary>Installs catalog mods as one consented batch.</summary>
[Payload(typeof(HytaleModsResult))]
[Command("re.product/hytale.mods.install", Summary = "Install Hytale mods",
    Execution = CommandExecution.LongRunning,
    Description =
        "Downloads the exact planned files into UserData/Mods, verifies them, and records them in "
        + "the content lock. Name collisions with another project and unreadable archives are "
        + "refused.",
    Examples = new[]
    {
        "rl hytale mods install --select modifold:example --allow-download --yes",
    })]
public sealed class HytaleModsInstallCommand(IHytaleCatalogOperations service)
    : ProductCommand<IHytaleCatalogOperations, HytaleModsInstallInput>(
        service, "hytale.mods.install");

/// <summary>Input for a catalog install.</summary>
public sealed record HytaleModsInstallInput(
    [property: Option("--select", required: true, help:
        "Comma-separated source:project or source:project@file selections.")]
    string Select,
    [property: Option("--instance", help:
        "The instance id or name; defaults to the selected instance."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance = null,
    [property: Flag("--allow-download", help: "Allow catalog downloads.",
        Effect = ParamEffect.Network)]
    bool AllowDownload = false,
    [property: Flag("--yes", help: "Confirm writing into UserData/Mods.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

/// <summary>Updates managed enabled mods as one consented batch.</summary>
[Payload(typeof(HytaleModsResult))]
[Command("re.product/hytale.mods.update", Summary = "Update Hytale mods",
    Execution = CommandExecution.LongRunning,
    Description =
        "Resolves the newest compatible file for every managed enabled mod and installs the "
        + "changed files as one batch. Local and disabled entries are left alone.",
    Examples = new[] { "rl hytale mods update --allow-download --yes" })]
public sealed class HytaleModsUpdateCommand(IHytaleCatalogOperations service)
    : ProductCommand<IHytaleCatalogOperations, HytaleModsUpdateInput>(
        service, "hytale.mods.update");

/// <summary>Input for a managed update.</summary>
public sealed record HytaleModsUpdateInput(
    [property: Option("--instance", help:
        "The instance id or name; defaults to the selected instance."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance = null,
    [property: Flag("--allow-download", help: "Allow catalog downloads.",
        Effect = ParamEffect.Network)]
    bool AllowDownload = false,
    [property: Flag("--yes", help: "Confirm writing into UserData/Mods.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

/// <summary>Checks managed mods for published updates without downloading.</summary>
[Payload(typeof(HytaleModUpdatePlan))]
[Command("re.product/hytale.mods.check", Summary = "Check Hytale mod updates", Execution = CommandExecution.ReadOnly,
    Description =
        "Resolves the newest compatible file for every managed enabled mod and reports the exact "
        + "file changes. Nothing is downloaded or written; run 'mods update' to apply them.",
    Examples = new[] { "rl hytale mods check --allow-network" })]
public sealed class HytaleModsCheckCommand(IHytaleCatalogOperations service)
    : ProductCommand<IHytaleCatalogOperations, HytaleModsCheckInput>(
        service, "hytale.mods.check");

/// <summary>Input for a read-only update check.</summary>
public sealed record HytaleModsCheckInput(
    [property: Option("--instance", help:
        "The instance id or name; defaults to the selected instance."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance = null,
    [property: Flag("--allow-network", help: "Allow catalog resolution.",
        Effect = ParamEffect.Network)]
    bool AllowNetwork = false);

/// <summary>Enables one or more installed mods by renaming their files.</summary>
[Payload(typeof(HytaleModsToggleView))]
[Command("re.product/hytale.mods.enable", Summary = "Enable a Hytale mod",
    Examples = new[] { "rl hytale mods enable example.jar --yes" })]
public sealed class HytaleModsEnableCommand(IHytaleCatalogOperations service)
    : ProductCommand<IHytaleCatalogOperations, HytaleModsToggleInput>(
        service, "hytale.mods.enable");

/// <summary>Disables one or more installed mods by renaming their files.</summary>
[Payload(typeof(HytaleModsToggleView))]
[Command("re.product/hytale.mods.disable", Summary = "Disable a Hytale mod",
    Examples = new[] { "rl hytale mods disable example.jar --yes" })]
public sealed class HytaleModsDisableCommand(IHytaleCatalogOperations service)
    : ProductCommand<IHytaleCatalogOperations, HytaleModsToggleInput>(
        service, "hytale.mods.disable");

/// <summary>Input for an enable or disable.</summary>
public sealed record HytaleModsToggleInput(
    [property: Argument("mods", help:
        "Comma-separated mod file names, source:project ids, project ids, or 'all'.")]
    string Mods,
    [property: Option("--instance", help:
        "The instance id or name; defaults to the selected instance."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance = null,
    [property: Flag("--yes", help: "Confirm renaming the mod file.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

/// <summary>Adds every Hytale catalog command to a plugin.</summary>
public static class HytaleCatalogCommandRegistration
{
    /// <summary>Registers the complete catalog command surface.</summary>
    public static void AddHytaleCatalogCommands(this IPluginBuilder builder)
    {
        builder.AddCommandsFromAssembly(
            typeof(HytaleCatalogCommandRegistration).Assembly,
            typeof(IHytaleCatalogOperations));
    }
}
