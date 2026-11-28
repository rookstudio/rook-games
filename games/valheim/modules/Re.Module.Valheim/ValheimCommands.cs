using Re.Abi;
using Re.Cli.Commands.Product;
using Re.Contracts.Commands;
using Re.Eco.Valheim;

namespace Re.Module.Valheim;

/// <summary>Valheim use cases exposed to the separate <c>rl valheim</c> surface.</summary>
public interface IValheimOperations : IProductOperations;

/// <summary>Shows Steam, install, loader and profile readiness.</summary>
[Command("re.product/valheim.status", Summary = "Show Valheim, BepInEx and mod status",
    PayloadType = "ValheimStatus",
    Examples = new[] { "rl valheim status" })]
public sealed class ValheimStatusCommand(IValheimOperations service)
    : ProductCommand<IValheimOperations, ValheimStatusInput>(service, "valheim.status");

/// <summary>Input for the status read.</summary>
public sealed record ValheimStatusInput();

/// <summary>Previews or starts Valheim, directly or through Steam.</summary>
[Command("re.product/valheim.play", Summary = "Play Valheim",
    PayloadType = "ValheimPlayView",
    Execution = CommandExecution.ExternalHandoff,
    Description =
        "Without --allow-launch this only shows the exact start. The default direct start runs "
        + "the BepInEx start script with SteamAppId/SteamGameId set; --via-steam asks the Steam "
        + "client to launch app 892970. Steam launch options are never modified.",
    Examples = new[]
    {
        "rl valheim play",
        "rl valheim play --allow-launch",
        "rl valheim play --via-steam --allow-launch",
        "rl valheim play --allow-launch --args \"-console\"",
    })]
public sealed class ValheimPlayCommand(IValheimOperations service)
    : ProductCommand<IValheimOperations, ValheimPlayInput>(service, "valheim.play");

/// <summary>Input for Play.</summary>
public sealed record ValheimPlayInput(
    [property: Flag("--allow-launch", help:
        "Actually start the game; without it the command only describes the start.",
        Effect = ParamEffect.Process)]
    bool AllowLaunch = false,
    [property: Flag("--via-steam", help:
        "Launch through the Steam client instead of the direct BepInEx script.")]
    bool ViaSteam = false,
    [property: Option("--args", help:
        "Extra game arguments, space-separated. Quote the whole value.")]
    string? Args = null);

/// <summary>Installs the BepInEx loader pack from Thunderstore.</summary>
[Command("re.product/valheim.loader.install", Summary = "Install the BepInEx loader for Valheim",
    PayloadType = "ValheimLoaderView",
    Execution = CommandExecution.LongRunning,
    Description =
        "Downloads the maintained Thunderstore BepInEx pack, strips its wrapper directory and "
        + "installs it beside the game. Every written file is recorded with a SHA-256. Refuses "
        + "while Valheim runs; existing unmanaged BepInEx files need --force.",
    Examples = new[]
    {
        "rl valheim loader install --allow-network --allow-write",
        "rl valheim loader install --allow-network --allow-write --force",
    })]
public sealed class ValheimLoaderInstallCommand(IValheimOperations service)
    : ProductCommand<IValheimOperations, ValheimLoaderInstallInput>(
        service, "valheim.loader.install");

/// <summary>Input for installing the loader.</summary>
public sealed record ValheimLoaderInstallInput(
    [property: Flag("--allow-network", help: "Allow the Thunderstore download.",
        Effect = ParamEffect.Network)]
    bool AllowNetwork = false,
    [property: Flag("--allow-write", help: "Write the loader files beside the game.",
        Effect = ParamEffect.Write)]
    bool AllowWrite = false,
    [property: Flag("--force", help:
        "Take ownership of BepInEx files this launcher did not install.",
        Effect = ParamEffect.Write)]
    bool Force = false);

/// <summary>Removes files this launcher installed for the loader.</summary>
[Command("re.product/valheim.loader.remove", Summary = "Remove the BepInEx loader",
    PayloadType = "ValheimLoaderView",
    Description =
        "Deletes only loader files whose bytes still match the recorded SHA-256. Files changed "
        + "after installation are kept and reported.",
    Examples = new[] { "rl valheim loader remove --yes" })]
public sealed class ValheimLoaderRemoveCommand(IValheimOperations service)
    : ProductCommand<IValheimOperations, ValheimLoaderRemoveInput>(
        service, "valheim.loader.remove");

/// <summary>Input for removing the loader.</summary>
public sealed record ValheimLoaderRemoveInput(
    [property: Flag("--yes", help: "Confirm deleting the loader files.",
        Effect = ParamEffect.Delete)]
    bool Yes = false);

/// <summary>Searches Thunderstore's Valheim community.</summary>
[Command("re.product/valheim.mods.search", Summary = "Search Valheim Thunderstore packages",
    PayloadType = "ValheimSearchView",
    Description = "Searches the public Thunderstore Valheim community; no authentication is used.",
    Examples = new[]
    {
        "rl valheim mods search Jotunn",
        "rl valheim mods search BepInEx --limit 5",
    })]
public sealed class ValheimModsSearchCommand(IValheimOperations service)
    : ProductCommand<IValheimOperations, ValheimModsSearchInput>(service, "valheim.mods.search");

/// <summary>Input for package search.</summary>
public sealed record ValheimModsSearchInput(
    [property: Argument("query", help: "Text to match against package names.")]
    string Query,
    [property: Option("--limit", help: "Maximum results, 1-100; defaults to 20.")]
    int? Limit = null);

/// <summary>Installs packages, dependencies and the loader when missing.</summary>
[Command("re.product/valheim.mods.install", Summary = "Install Valheim Thunderstore packages",
    PayloadType = "ValheimModsView",
    Execution = CommandExecution.LongRunning,
    Description =
        "Resolves each package to the latest or exact version, recursively resolves exact "
        + "dependencies and installs them into the active profile. When BepInEx is missing it is "
        + "installed from the latest loader pack first. One command takes a clean install to modded.",
    Examples = new[]
    {
        "rl valheim mods install Jotunn --allow-network --allow-write",
        "rl valheim mods install denikson/BepInExPack_Valheim-5.4.2360 --allow-network --allow-write",
        "rl valheim mods install Jotunn,BepInEx_ConfigurationManager --allow-network --allow-write",
    })]
public sealed class ValheimModsInstallCommand(IValheimOperations service)
    : ProductCommand<IValheimOperations, ValheimModsInstallInput>(
        service, "valheim.mods.install");

/// <summary>Input for installing packages.</summary>
public sealed record ValheimModsInstallInput(
    [property: Argument("packages", help:
        "One or more packages, comma-separated. Accepts Namespace/Name, Namespace-Name, "
        + "Namespace-Name-Version, Namespace/Name@version, or a unique search name.")]
    string Packages,
    [property: Flag("--allow-network", help: "Allow Thunderstore metadata and downloads.",
        Effect = ParamEffect.Network)]
    bool AllowNetwork = false,
    [property: Flag("--allow-write", help: "Write packages into the active profile.",
        Effect = ParamEffect.Write)]
    bool AllowWrite = false);

/// <summary>Lists packages in the active profile.</summary>
[Command("re.product/valheim.mods.list", Summary = "List installed Valheim packages",
    PayloadType = "ValheimModsView",
    Examples = new[] { "rl valheim mods list", "rl valheim mods list --all" })]
public sealed class ValheimModsListCommand(IValheimOperations service)
    : ProductCommand<IValheimOperations, ValheimModsListInput>(service, "valheim.mods.list");

/// <summary>Input for the package listing.</summary>
public sealed record ValheimModsListInput(
    [property: Flag("--all", help: "Include disabled packages.")]
    bool All = false);

/// <summary>Enables packages.</summary>
[Command("re.product/valheim.mods.enable", Summary = "Enable Valheim packages",
    PayloadType = "ValheimModsView",
    Examples = new[] { "rl valheim mods enable Jotunn" })]
public sealed class ValheimModsEnableCommand(IValheimOperations service)
    : ProductCommand<IValheimOperations, ValheimModsEnableInput>(service, "valheim.mods.enable");

/// <summary>Input for enabling packages.</summary>
public sealed record ValheimModsEnableInput(
    [property: Argument("packages", help: "Packages to enable, comma-separated.")]
    string Packages,
    [property: Flag("--force", help: "Allow enabling without extra confirmation.",
        Effect = ParamEffect.Write)]
    bool Force = false);

/// <summary>Disables packages, refusing to orphan enabled dependents without --force.</summary>
[Command("re.product/valheim.mods.disable", Summary = "Disable Valheim packages",
    PayloadType = "ValheimModsView",
    Examples = new[] { "rl valheim mods disable Jotunn", "rl valheim mods disable Jotunn --force" })]
public sealed class ValheimModsDisableCommand(IValheimOperations service)
    : ProductCommand<IValheimOperations, ValheimModsDisableInput>(service, "valheim.mods.disable");

/// <summary>Input for disabling packages.</summary>
public sealed record ValheimModsDisableInput(
    [property: Argument("packages", help: "Packages to disable, comma-separated.")]
    string Packages,
    [property: Flag("--force", help: "Also disable enabled dependents.",
        Effect = ParamEffect.Write)]
    bool Force = false);

/// <summary>Removes packages and only the files they still own unchanged.</summary>
[Command("re.product/valheim.mods.remove", Summary = "Remove Valheim packages",
    PayloadType = "ValheimModsView",
    Examples = new[]
    {
        "rl valheim mods remove Jotunn --yes",
        "rl valheim mods remove Jotunn --yes --force",
    })]
public sealed class ValheimModsRemoveCommand(IValheimOperations service)
    : ProductCommand<IValheimOperations, ValheimModsRemoveInput>(service, "valheim.mods.remove");

/// <summary>Input for removing packages.</summary>
public sealed record ValheimModsRemoveInput(
    [property: Argument("packages", help: "Packages to remove, comma-separated.")]
    string Packages,
    [property: Flag("--force", help: "Also disable enabled dependents.",
        Effect = ParamEffect.Write)]
    bool Force = false,
    [property: Flag("--yes", help: "Confirm deleting owned files.",
        Effect = ParamEffect.Delete)]
    bool Yes = false);

/// <summary>Compares installed packages with Thunderstore's latest versions.</summary>
[Command("re.product/valheim.mods.outdated", Summary = "Show outdated Valheim packages",
    PayloadType = "ValheimUpdatesView",
    Examples = new[] { "rl valheim mods outdated --allow-network" })]
public sealed class ValheimModsOutdatedCommand(IValheimOperations service)
    : ProductCommand<IValheimOperations, ValheimModsOutdatedInput>(
        service, "valheim.mods.outdated");

/// <summary>Input for the outdated check.</summary>
public sealed record ValheimModsOutdatedInput(
    [property: Flag("--allow-network", help: "Allow Thunderstore metadata requests.",
        Effect = ParamEffect.Network)]
    bool AllowNetwork = false);

/// <summary>Updates named packages or every outdated package.</summary>
[Command("re.product/valheim.mods.update", Summary = "Update Valheim packages",
    PayloadType = "ValheimUpdatesView",
    Execution = CommandExecution.LongRunning,
    Examples = new[]
    {
        "rl valheim mods update all --allow-network --allow-write",
        "rl valheim mods update Jotunn --allow-network --allow-write",
    })]
public sealed class ValheimModsUpdateCommand(IValheimOperations service)
    : ProductCommand<IValheimOperations, ValheimModsUpdateInput>(service, "valheim.mods.update");

/// <summary>Input for updating packages.</summary>
public sealed record ValheimModsUpdateInput(
    [property: Argument("packages", help:
        "Packages to update, comma-separated, or the word 'all'.")]
    string Packages,
    [property: Flag("--allow-network", help: "Allow Thunderstore metadata and downloads.",
        Effect = ParamEffect.Network)]
    bool AllowNetwork = false,
    [property: Flag("--allow-write", help: "Write updated packages into the active profile.",
        Effect = ParamEffect.Write)]
    bool AllowWrite = false);

/// <summary>Lists profiles and the active one.</summary>
[Command("re.product/valheim.profiles.list", Summary = "List Valheim profiles",
    PayloadType = "ValheimProfilesView",
    Examples = new[] { "rl valheim profiles list" })]
public sealed class ValheimProfilesListCommand(IValheimOperations service)
    : ProductCommand<IValheimOperations, ValheimProfilesListInput>(
        service, "valheim.profiles.list");

/// <summary>Input for the profile listing.</summary>
public sealed record ValheimProfilesListInput();

/// <summary>Creates a profile.</summary>
[Command("re.product/valheim.profiles.create", Summary = "Create a Valheim profile",
    PayloadType = "ValheimProfileView",
    Examples = new[] { "rl valheim profiles create testing" })]
public sealed class ValheimProfilesCreateCommand(IValheimOperations service)
    : ProductCommand<IValheimOperations, ValheimProfilesCreateInput>(
        service, "valheim.profiles.create");

/// <summary>Input for creating a profile.</summary>
public sealed record ValheimProfilesCreateInput(
    [property: Argument("name", help: "One directory name for the profile.")]
    string Name);

/// <summary>Links the game at one profile in a single command.</summary>
[Command("re.product/valheim.profiles.use", Summary = "Activate a Valheim profile",
    PayloadType = "ValheimProfileView",
    Description =
        "Repoints the game's BepInEx content links at the profile. Packages are not reinstalled. "
        + "A real non-empty directory is refused unless --adopt is passed.",
    Examples = new[]
    {
        "rl valheim profiles use testing --yes",
        "rl valheim profiles use testing --yes --adopt",
    })]
public sealed class ValheimProfilesUseCommand(IValheimOperations service)
    : ProductCommand<IValheimOperations, ValheimProfilesUseInput>(
        service, "valheim.profiles.use");

/// <summary>Input for activating a profile.</summary>
public sealed record ValheimProfilesUseInput(
    [property: Argument("name", help: "Profile to link into the game.")]
    string Name,
    [property: Flag("--yes", help: "Confirm repointing the game links.",
        Effect = ParamEffect.Write)]
    bool Yes = false,
    [property: Flag("--adopt", help:
        "Move unmanaged files from the game's BepInEx directories into the profile first.",
        Effect = ParamEffect.Write)]
    bool Adopt = false);

/// <summary>Deletes an inactive profile.</summary>
[Command("re.product/valheim.profiles.delete", Summary = "Delete a Valheim profile",
    PayloadType = "ValheimProfileView",
    Examples = new[] { "rl valheim profiles delete testing --yes" })]
public sealed class ValheimProfilesDeleteCommand(IValheimOperations service)
    : ProductCommand<IValheimOperations, ValheimProfilesDeleteInput>(
        service, "valheim.profiles.delete");

/// <summary>Input for deleting a profile.</summary>
public sealed record ValheimProfilesDeleteInput(
    [property: Argument("name", help: "Profile to delete; must not be active.")]
    string Name,
    [property: Flag("--yes", help: "Confirm deleting the profile directory.",
        Effect = ParamEffect.Delete)]
    bool Yes = false);

/// <summary>Exports a profile document for another machine.</summary>
[Command("re.product/valheim.profiles.export", Summary = "Export a Valheim profile",
    PayloadType = "ValheimProfileView",
    Examples = new[] { "rl valheim profiles export default ./valheim-profile.json --yes" })]
public sealed class ValheimProfilesExportCommand(IValheimOperations service)
    : ProductCommand<IValheimOperations, ValheimProfilesExportInput>(
        service, "valheim.profiles.export");

/// <summary>Input for exporting a profile.</summary>
public sealed record ValheimProfilesExportInput(
    [property: Argument("name", help: "Profile to export.")]
    string Name,
    [property: Argument("path", help: "Destination JSON file.", Control = ParamControl.File)]
    string Path,
    [property: Flag("--yes", help: "Write the profile file.", Effect = ParamEffect.Write)]
    bool Yes = false);

/// <summary>Imports a profile document.</summary>
[Command("re.product/valheim.profiles.import", Summary = "Import a Valheim profile",
    PayloadType = "ValheimProfileView",
    Examples = new[]
    {
        "rl valheim profiles import ./valheim-profile.json",
        "rl valheim profiles import ./valheim-profile.json --name testing --overwrite",
    })]
public sealed class ValheimProfilesImportCommand(IValheimOperations service)
    : ProductCommand<IValheimOperations, ValheimProfilesImportInput>(
        service, "valheim.profiles.import");

/// <summary>Input for importing a profile.</summary>
public sealed record ValheimProfilesImportInput(
    [property: Argument("path", help: "Source profile JSON file.", Control = ParamControl.File)]
    string Path,
    [property: Option("--name", help: "Profile name to create; defaults to the document name.")]
    string? Name = null,
    [property: Flag("--overwrite", help: "Replace an existing profile directory.",
        Effect = ParamEffect.Write)]
    bool Overwrite = false);

/// <summary>Adds every Valheim command to a plugin.</summary>
public static class ValheimCommandRegistration
{
    /// <summary>Registers status, launch, loader, mod and profile commands.</summary>
    public static void AddValheimCommands(this IPluginBuilder builder)
    {
        builder.AddCommand<ValheimStatusCommand, ValheimStatusInput, ProductCommandResult>();
        builder.AddCommand<ValheimPlayCommand, ValheimPlayInput, ProductCommandResult>();
        builder.AddCommand<ValheimLoaderInstallCommand, ValheimLoaderInstallInput,
            ProductCommandResult>();
        builder.AddCommand<ValheimLoaderRemoveCommand, ValheimLoaderRemoveInput,
            ProductCommandResult>();
        builder.AddCommand<ValheimModsSearchCommand, ValheimModsSearchInput,
            ProductCommandResult>();
        builder.AddCommand<ValheimModsInstallCommand, ValheimModsInstallInput,
            ProductCommandResult>();
        builder.AddCommand<ValheimModsListCommand, ValheimModsListInput, ProductCommandResult>();
        builder.AddCommand<ValheimModsEnableCommand, ValheimModsEnableInput, ProductCommandResult>();
        builder.AddCommand<ValheimModsDisableCommand, ValheimModsDisableInput,
            ProductCommandResult>();
        builder.AddCommand<ValheimModsRemoveCommand, ValheimModsRemoveInput, ProductCommandResult>();
        builder.AddCommand<ValheimModsOutdatedCommand, ValheimModsOutdatedInput,
            ProductCommandResult>();
        builder.AddCommand<ValheimModsUpdateCommand, ValheimModsUpdateInput,
            ProductCommandResult>();
        builder.AddCommand<ValheimProfilesListCommand, ValheimProfilesListInput,
            ProductCommandResult>();
        builder.AddCommand<ValheimProfilesCreateCommand, ValheimProfilesCreateInput,
            ProductCommandResult>();
        builder.AddCommand<ValheimProfilesUseCommand, ValheimProfilesUseInput,
            ProductCommandResult>();
        builder.AddCommand<ValheimProfilesDeleteCommand, ValheimProfilesDeleteInput,
            ProductCommandResult>();
        builder.AddCommand<ValheimProfilesExportCommand, ValheimProfilesExportInput,
            ProductCommandResult>();
        builder.AddCommand<ValheimProfilesImportCommand, ValheimProfilesImportInput,
            ProductCommandResult>();
    }
}
