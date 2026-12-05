using Re.Abi;
using Re.Contracts.Commands;
using Re.Eco.Drg;

namespace Re.Module.Drg;

/// <summary>DRG use cases exposed to the separate <c>rl drg</c> surface.</summary>
public interface IDrgOperations : IProductOperations;

/// <summary>Shows Steam, install, profile and integration readiness.</summary>
[Command("re.product/drg.status", Summary = "Show Deep Rock Galactic and mod status",
    PayloadType = "DrgStatus",
    Examples = new[] { "rl drg status" })]
public sealed class DrgStatusCommand(IDrgOperations service)
    : ProductCommand<IDrgOperations, DrgStatusInput>(service, "drg.status");

/// <summary>Input for the status read.</summary>
public sealed record DrgStatusInput();

/// <summary>Opens Steam's install flow for the game.</summary>
[Command("re.product/drg.install", Summary = "Install Deep Rock Galactic through Steam",
    Execution = CommandExecution.ExternalHandoff,
    Description =
        "Deep Rock Galactic is supported only through Steam. This asks the Steam client to open "
        + "the game's install flow; Steam performs the download and updates.",
    Examples = new[] { "rl drg install --allow-launch" })]
public sealed class DrgInstallCommand(IDrgOperations service)
    : ProductCommand<IDrgOperations, DrgInstallInput>(service, "drg.install");

/// <summary>Input for the Steam install request.</summary>
public sealed record DrgInstallInput(
    [property: Flag("--allow-launch", help:
        "Actually ask Steam to open the install flow; without it the command only describes it.",
        Effect = ParamEffect.Process)]
    bool AllowLaunch = false);

/// <summary>Asks Steam to launch DRG, with the external integration disabled when present.</summary>
[Command("re.product/drg.play", Summary = "Play Deep Rock Galactic through Steam",
    PayloadType = "DrgPlayView",
    Execution = CommandExecution.ExternalHandoff,
    Description =
        "Asks the running Steam client to launch app 548430. When a Rook integration is "
        + "installed, the request carries -disablemodding so the built-in mod manager does not "
        + "fight the external pak. Steam owns the process and its Proton mapping.",
    Examples = new[]
    {
        "rl drg play",
        "rl drg play --allow-launch",
        "rl drg play --allow-launch --args \"-log\"",
    })]
public sealed class DrgPlayCommand(IDrgOperations service)
    : ProductCommand<IDrgOperations, DrgPlayInput>(service, "drg.play");

/// <summary>Input for Play.</summary>
public sealed record DrgPlayInput(
    [property: Flag("--allow-launch", help:
        "Actually ask Steam to start the game; without it the command only describes the request.",
        Effect = ParamEffect.Process)]
    bool AllowLaunch = false,
    [property: Option("--args", help:
        "Extra game arguments, space-separated. Quote the whole value.")]
    string? Args = null);

/// <summary>Adds local paks/zips or direct URLs to the active profile.</summary>
[Command("re.product/drg.mods.add", Summary = "Add DRG mods to the active profile",
    PayloadType = "DrgModsView",
    Execution = CommandExecution.LongRunning,
    Description =
        "Copies a local .pak or a zip containing one into the content-addressed library, or "
        + "downloads a direct HTTP(S) pak/zip. A mod.io catalogue link needs an account and is "
        + "deliberately refused; download the file and add it locally. Adding does not touch the "
        + "game; run: rl drg mods apply --allow-write.",
    Examples = new[]
    {
        "rl drg mods add ./MyMod.pak --allow-write",
        "rl drg mods add ./MyMod.zip --name \"My Mod\" --allow-write",
        "rl drg mods add https://example.org/MyMod.pak --allow-network --allow-write",
    })]
public sealed class DrgModsAddCommand(IDrgOperations service)
    : ProductCommand<IDrgOperations, DrgModsAddInput>(service, "drg.mods.add");

/// <summary>Input for adding mods.</summary>
public sealed record DrgModsAddInput(
    [property: Argument("sources", help:
        "One or more local paths or direct URLs, comma-separated.")]
    string Sources,
    [property: Option("--name", help:
        "Profile display name for a single source; defaults to the file name.")]
    string? Name = null,
    [property: Flag("--allow-network", help: "Allow direct URL downloads.",
        Effect = ParamEffect.Network)]
    bool AllowNetwork = false,
    [property: Flag("--allow-write", help: "Write the mod into the launcher library.",
        Effect = ParamEffect.Write)]
    bool AllowWrite = false);

/// <summary>Adds and applies the active profile in one command.</summary>
[Command("re.product/drg.mods.install", Summary = "Add and install DRG mods",
    PayloadType = "DrgIntegrationView",
    Execution = CommandExecution.LongRunning,
    Description =
        "Adds the sources to the active profile and immediately builds and installs mods_P.pak. "
        + "The game must be closed for the install half.",
    Examples = new[]
    {
        "rl drg mods install ./MyMod.pak --allow-write",
        "rl drg mods install https://example.org/MyMod.pak --allow-network --allow-write",
    })]
public sealed class DrgModsInstallCommand(IDrgOperations service)
    : ProductCommand<IDrgOperations, DrgModsInstallInput>(service, "drg.mods.install");

/// <summary>Input for install.</summary>
public sealed record DrgModsInstallInput(
    [property: Argument("sources", help: "One or more local paths or direct URLs, comma-separated.")]
    string Sources,
    [property: Option("--name", help: "Profile display name for a single source.")]
    string? Name = null,
    [property: Flag("--allow-network", help: "Allow direct URL downloads.",
        Effect = ParamEffect.Network)]
    bool AllowNetwork = false,
    [property: Flag("--allow-write", help: "Write the library and the game pak.",
        Effect = ParamEffect.Write)]
    bool AllowWrite = false);

/// <summary>Lists the active profile and the installed integration.</summary>
[Command("re.product/drg.mods.list", Summary = "List DRG mods",
    PayloadType = "DrgModsView",
    Examples = new[] { "rl drg mods list" })]
public sealed class DrgModsListCommand(IDrgOperations service)
    : ProductCommand<IDrgOperations, DrgModsListInput>(service, "drg.mods.list");

/// <summary>Input for the mod listing.</summary>
public sealed record DrgModsListInput();

/// <summary>Enables profile entries.</summary>
[Command("re.product/drg.mods.enable", Summary = "Enable DRG mods",
    PayloadType = "DrgModsView",
    Examples = new[] { "rl drg mods enable MyMod", "rl drg mods enable all" })]
public sealed class DrgModsEnableCommand(IDrgOperations service)
    : ProductCommand<IDrgOperations, DrgModsEnableInput>(service, "drg.mods.enable");

/// <summary>Input for enabling mods.</summary>
public sealed record DrgModsEnableInput(
    [property: Argument("mods", help: "Mod names, comma-separated, or 'all'.")]
    string Mods);

/// <summary>Disables profile entries.</summary>
[Command("re.product/drg.mods.disable", Summary = "Disable DRG mods",
    PayloadType = "DrgModsView",
    Examples = new[] { "rl drg mods disable MyMod", "rl drg mods disable all" })]
public sealed class DrgModsDisableCommand(IDrgOperations service)
    : ProductCommand<IDrgOperations, DrgModsDisableInput>(service, "drg.mods.disable");

/// <summary>Input for disabling mods.</summary>
public sealed record DrgModsDisableInput(
    [property: Argument("mods", help: "Mod names, comma-separated, or 'all'.")]
    string Mods);

/// <summary>Removes profile entries; library files stay for other profiles.</summary>
[Command("re.product/drg.mods.remove", Summary = "Remove DRG mods from the profile",
    PayloadType = "DrgModsView",
    Examples = new[] { "rl drg mods remove MyMod --yes" })]
public sealed class DrgModsRemoveCommand(IDrgOperations service)
    : ProductCommand<IDrgOperations, DrgModsRemoveInput>(service, "drg.mods.remove");

/// <summary>Input for removing mods.</summary>
public sealed record DrgModsRemoveInput(
    [property: Argument("mods", help: "Mod names, comma-separated, or 'all'.")]
    string Mods,
    [property: Flag("--yes", help: "Confirm removing the entries.",
        Effect = ParamEffect.Delete)]
    bool Yes = false);

/// <summary>Moves named entries to the front; the first mod wins a path conflict.</summary>
[Command("re.product/drg.mods.order", Summary = "Set DRG mod load order",
    PayloadType = "DrgModsView",
    Examples = new[] { "rl drg mods order Fix Patch BaseMod" })]
public sealed class DrgModsOrderCommand(IDrgOperations service)
    : ProductCommand<IDrgOperations, DrgModsOrderInput>(service, "drg.mods.order");

/// <summary>Input for ordering mods.</summary>
public sealed record DrgModsOrderInput(
    [property: Argument("mods", help:
        "Mod names in the desired front-to-back order, comma-separated.")]
    string Mods);

/// <summary>Re-downloads URL-backed entries.</summary>
[Command("re.product/drg.mods.update", Summary = "Update DRG mod sources",
    PayloadType = "DrgModsView",
    Execution = CommandExecution.LongRunning,
    Examples = new[]
    {
        "rl drg mods update all --allow-network --allow-write",
        "rl drg mods update MyMod --allow-network --allow-write",
    })]
public sealed class DrgModsUpdateCommand(IDrgOperations service)
    : ProductCommand<IDrgOperations, DrgModsUpdateInput>(service, "drg.mods.update");

/// <summary>Input for updating mod sources.</summary>
public sealed record DrgModsUpdateInput(
    [property: Argument("mods", help: "Mod names, comma-separated, or 'all'.")]
    string Mods,
    [property: Flag("--allow-network", help: "Allow URL downloads.",
        Effect = ParamEffect.Network)]
    bool AllowNetwork = false,
    [property: Flag("--allow-write", help: "Write changed content into the library.",
        Effect = ParamEffect.Write)]
    bool AllowWrite = false);

/// <summary>Builds and installs the active profile as mods_P.pak.</summary>
[Command("re.product/drg.mods.apply", Summary = "Install the active DRG profile",
    PayloadType = "DrgIntegrationView",
    Execution = CommandExecution.LongRunning,
    Description =
        "Builds one mods_P.pak from the enabled profile entries and the game's current pak, then "
        + "atomically replaces FSD/Content/Paks/mods_P.pak. The game must be closed.",
    Examples = new[]
    {
        "rl drg mods apply --allow-write",
        "rl drg mods apply --allow-write --force",
    })]
public sealed class DrgModsApplyCommand(IDrgOperations service)
    : ProductCommand<IDrgOperations, DrgModsApplyInput>(service, "drg.mods.apply");

/// <summary>Input for applying the profile.</summary>
public sealed record DrgModsApplyInput(
    [property: Flag("--allow-write", help: "Write mods_P.pak into the game.",
        Effect = ParamEffect.Write)]
    bool AllowWrite = false,
    [property: Flag("--force", help: "Replace a pak Rook did not build.",
        Effect = ParamEffect.Write)]
    bool Force = false);

/// <summary>Removes the integration pak.</summary>
[Command("re.product/drg.mods.uninstall", Summary = "Remove the DRG integration pak",
    PayloadType = "DrgIntegrationView",
    Examples = new[]
    {
        "rl drg mods uninstall --yes",
        "rl drg mods uninstall --yes --force",
    })]
public sealed class DrgModsUninstallCommand(IDrgOperations service)
    : ProductCommand<IDrgOperations, DrgModsUninstallInput>(service, "drg.mods.uninstall");

/// <summary>Input for uninstall.</summary>
public sealed record DrgModsUninstallInput(
    [property: Flag("--yes", help: "Confirm removing mods_P.pak.",
        Effect = ParamEffect.Delete)]
    bool Yes = false,
    [property: Flag("--force", help: "Remove a pak Rook did not build.",
        Effect = ParamEffect.Write)]
    bool Force = false);

/// <summary>Lists profiles.</summary>
[Command("re.product/drg.profiles.list", Summary = "List DRG profiles",
    PayloadType = "DrgProfilesView",
    Examples = new[] { "rl drg profiles list" })]
public sealed class DrgProfilesListCommand(IDrgOperations service)
    : ProductCommand<IDrgOperations, DrgProfilesListInput>(service, "drg.profiles.list");

/// <summary>Input for the profile listing.</summary>
public sealed record DrgProfilesListInput();

/// <summary>Creates a profile.</summary>
[Command("re.product/drg.profiles.create", Summary = "Create a DRG profile",
    PayloadType = "DrgProfileView",
    Examples = new[] { "rl drg profiles create testing" })]
public sealed class DrgProfilesCreateCommand(IDrgOperations service)
    : ProductCommand<IDrgOperations, DrgProfilesCreateInput>(service, "drg.profiles.create");

/// <summary>Input for creating a profile.</summary>
public sealed record DrgProfilesCreateInput(
    [property: Argument("name", help: "Profile name, up to 64 safe characters.")]
    string Name);

/// <summary>Switches the active profile.</summary>
[Command("re.product/drg.profiles.use", Summary = "Switch the active DRG profile",
    PayloadType = "DrgProfileView",
    Description =
        "Changes the profile the next apply uses. The installed mods_P.pak is left alone and is "
        + "reported stale until: rl drg mods apply --allow-write.",
    Examples = new[] { "rl drg profiles use testing --yes" })]
public sealed class DrgProfilesUseCommand(IDrgOperations service)
    : ProductCommand<IDrgOperations, DrgProfilesUseInput>(service, "drg.profiles.use");

/// <summary>Input for switching profiles.</summary>
public sealed record DrgProfilesUseInput(
    [property: Argument("name", help: "Profile name.")]
    string Name,
    [property: Flag("--yes", help: "Confirm switching the active profile.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

/// <summary>Deletes an inactive profile.</summary>
[Command("re.product/drg.profiles.delete", Summary = "Delete a DRG profile",
    PayloadType = "DrgProfileView",
    Examples = new[] { "rl drg profiles delete testing --yes" })]
public sealed class DrgProfilesDeleteCommand(IDrgOperations service)
    : ProductCommand<IDrgOperations, DrgProfilesDeleteInput>(service, "drg.profiles.delete");

/// <summary>Input for deleting a profile.</summary>
public sealed record DrgProfilesDeleteInput(
    [property: Argument("name", help: "Profile name.")]
    string Name,
    [property: Flag("--yes", help: "Confirm deleting the profile document.",
        Effect = ParamEffect.Delete)]
    bool Yes = false);

/// <summary>Adds every DRG command to a plugin.</summary>
public static class DrgCommandRegistration
{
    /// <summary>Registers status, launch, mod and profile commands.</summary>
    public static void AddDrgCommands(this IPluginBuilder builder)
    {
        builder.AddCommand<DrgStatusCommand, DrgStatusInput, ProductCommandResult>();
        builder.AddCommand<DrgInstallCommand, DrgInstallInput, ProductCommandResult>();
        builder.AddCommand<DrgPlayCommand, DrgPlayInput, ProductCommandResult>();
        builder.AddCommand<DrgModsAddCommand, DrgModsAddInput, ProductCommandResult>();
        builder.AddCommand<DrgModsInstallCommand, DrgModsInstallInput, ProductCommandResult>();
        builder.AddCommand<DrgModsListCommand, DrgModsListInput, ProductCommandResult>();
        builder.AddCommand<DrgModsEnableCommand, DrgModsEnableInput, ProductCommandResult>();
        builder.AddCommand<DrgModsDisableCommand, DrgModsDisableInput, ProductCommandResult>();
        builder.AddCommand<DrgModsRemoveCommand, DrgModsRemoveInput, ProductCommandResult>();
        builder.AddCommand<DrgModsOrderCommand, DrgModsOrderInput, ProductCommandResult>();
        builder.AddCommand<DrgModsUpdateCommand, DrgModsUpdateInput, ProductCommandResult>();
        builder.AddCommand<DrgModsApplyCommand, DrgModsApplyInput, ProductCommandResult>();
        builder.AddCommand<DrgModsUninstallCommand, DrgModsUninstallInput, ProductCommandResult>();
        builder.AddCommand<DrgProfilesListCommand, DrgProfilesListInput, ProductCommandResult>();
        builder.AddCommand<DrgProfilesCreateCommand, DrgProfilesCreateInput, ProductCommandResult>();
        builder.AddCommand<DrgProfilesUseCommand, DrgProfilesUseInput, ProductCommandResult>();
        builder.AddCommand<DrgProfilesDeleteCommand, DrgProfilesDeleteInput, ProductCommandResult>();
    }
}
