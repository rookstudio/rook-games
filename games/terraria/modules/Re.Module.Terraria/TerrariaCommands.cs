using Re.Abi;
using Re.Contracts.Commands;
using Re.Eco.Terraria;

namespace Re.Module.Terraria;

/// <summary>Terraria use cases exposed to the separate <c>rl terraria</c> surface.</summary>
public interface ITerrariaOperations : IProductOperations;

/// <summary>Shows Steam, app and mod readiness.</summary>
[Command("re.product/terraria.status", Summary = "Show Terraria and tModLoader status",
    PayloadType = "TerrariaStatus",
    Examples = new[] { "rl terraria status" })]
public sealed class TerrariaStatusCommand(ITerrariaOperations service)
    : ProductCommand<ITerrariaOperations, TerrariaStatusInput>(service, "terraria.status");

/// <summary>Input for the status read.</summary>
public sealed record TerrariaStatusInput();

/// <summary>Opens Steam's install flow for one edition.</summary>
[Command("re.product/terraria.install", Summary = "Install Terraria or tModLoader through Steam",
    Execution = CommandExecution.ExternalHandoff,
    Description =
        "Terraria is supported only through Steam. This opens Steam's own install flow for "
        + "tModLoader (the default) and, when needed, the vanilla Terraria app it depends on. "
        + "Steam performs the download; use 'rl terraria status' to see when it is complete.",
    Examples = new[]
    {
        "rl terraria install --allow-launch",
        "rl terraria install --edition vanilla --allow-launch",
    })]
public sealed class TerrariaInstallCommand(ITerrariaOperations service)
    : ProductCommand<ITerrariaOperations, TerrariaInstallInput>(service, "terraria.install");

/// <summary>Input for the Steam install request.</summary>
public sealed record TerrariaInstallInput(
    [property: Option("--edition", help:
        "vanilla or tmodloader; defaults to tmodloader. tModLoader also needs the vanilla app.")]
    TerrariaEdition? Edition = null,
    [property: Flag("--allow-launch", help:
        "Actually ask Steam to open its install flow; without it the command only describes the "
        + "request.", Effect = ParamEffect.Process)]
    bool AllowLaunch = false);

/// <summary>Asks Steam to launch one installed edition.</summary>
[Command("re.product/terraria.play", Summary = "Play Terraria or tModLoader through Steam",
    Execution = CommandExecution.ExternalHandoff,
    Description =
        "Asks the running Steam client to start the selected app. Steam owns the game process and "
        + "its Workshop updates; the command returns when Steam accepts the request.",
    Examples = new[]
    {
        "rl terraria play --allow-launch",
        "rl terraria play --edition vanilla --allow-launch",
    })]
public sealed class TerrariaPlayCommand(ITerrariaOperations service)
    : ProductCommand<ITerrariaOperations, TerrariaPlayInput>(service, "terraria.play");

/// <summary>Input for Play.</summary>
public sealed record TerrariaPlayInput(
    [property: Option("--edition", help:
        "vanilla or tmodloader; defaults to the best installed edition.")]
    TerrariaEdition? Edition = null,
    [property: Flag("--allow-launch", help:
        "Actually ask Steam to start the game; without it the command describes the request.",
        Effect = ParamEffect.Process)]
    bool AllowLaunch = false);

/// <summary>Lists Workshop and locally installed tModLoader mods and their enabled state.</summary>
[Command("re.product/terraria.mods.list", Summary = "List tModLoader mods",
    PayloadType = "TerrariaModsView",
    Examples = new[] { "rl terraria mods list" })]
public sealed class TerrariaModsListCommand(ITerrariaOperations service)
    : ProductCommand<ITerrariaOperations, TerrariaModsListInput>(service, "terraria.mods.list");

/// <summary>Input for the mod listing.</summary>
public sealed record TerrariaModsListInput();

/// <summary>Searches the public tModLoader Workshop catalog.</summary>
[Command("re.product/terraria.mods.search", Summary = "Search tModLoader Workshop mods",
    PayloadType = "TerrariaModSearchView",
    Description =
        "Searches the public tModLoader catalog. Results are metadata; installation still goes "
        + "through the Steam client and needs an explicit consent.",
    Examples = new[] { "rl terraria mods search Calamity", "rl terraria mods search Census --limit 5" })]
public sealed class TerrariaModsSearchCommand(ITerrariaOperations service)
    : ProductCommand<ITerrariaOperations, TerrariaModsSearchInput>(service, "terraria.mods.search");

/// <summary>Input for mod search.</summary>
public sealed record TerrariaModsSearchInput(
    [property: Argument("query", help: "Text to match against a mod's internal or display name.")]
    string Query,
    [property: Option("--limit", help: "Maximum results, 1-100; defaults to 20.")]
    int? Limit = null);

/// <summary>Downloads and enables Workshop mods plus their dependencies.</summary>
[Command("re.product/terraria.mods.install", Summary = "Install tModLoader Workshop mods",
    Execution = CommandExecution.LongRunning,
    Description =
        "Resolves each Workshop id or internal name, asks the Steam client to download the item, "
        + "waits for the content to settle, then adds the mod and its dependencies to "
        + "tModLoader's enabled.json. Existing downloads are reused unless --force is passed.",
    Examples = new[]
    {
        "rl terraria mods install CalamityMod --allow-sources --allow-launch",
        "rl terraria mods install 2562953970 --allow-sources --allow-launch",
    })]
public sealed class TerrariaModsInstallCommand(ITerrariaOperations service)
    : ProductCommand<ITerrariaOperations, TerrariaModsInstallInput>(
        service, "terraria.mods.install");

/// <summary>Input for installing mods.</summary>
public sealed record TerrariaModsInstallInput(
    [property: Argument("mods", help:
        "A Workshop id or internal mod name; comma-separate several values.")]
    string Mods,
    [property: Flag("--allow-sources", help:
        "Allow the public mod catalog and Steam Workshop download.",
        Effect = ParamEffect.Network)]
    bool AllowSources = false,
    [property: Flag("--allow-launch", help:
        "Allow starting the Steam client to perform the download.",
        Effect = ParamEffect.Process, Requires = new[] { "allow-sources" })]
    bool AllowLaunch = false,
    [property: Flag("--force", help:
        "Re-download an item that is already on disk, refreshing it.",
        Effect = ParamEffect.Write)]
    bool Force = false);

/// <summary>Lists local Terraria worlds without parsing the binary format.</summary>
[Command("re.product/terraria.worlds.list", Summary = "List local Terraria worlds",
    PayloadType = "TerrariaLocalListView",
    Examples = new[] { "rl terraria worlds list" })]
public sealed class TerrariaWorldsCommand(ITerrariaOperations service)
    : ProductCommand<ITerrariaOperations, TerrariaWorldsInput>(service, "terraria.worlds.list");

/// <summary>Input for the world listing.</summary>
public sealed record TerrariaWorldsInput();

/// <summary>Renames one local Terraria world.</summary>
[Command("re.product/terraria.worlds.rename", Summary = "Rename a local Terraria world",
    Examples = new[] { "rl terraria worlds rename Main --to NewMain" })]
public sealed class TerrariaWorldRenameCommand(ITerrariaOperations service)
    : ProductCommand<ITerrariaOperations, TerrariaWorldRenameInput>(
        service, "terraria.worlds.rename");

/// <summary>Input for renaming a world.</summary>
public sealed record TerrariaWorldRenameInput(
    [property: Argument("name")] string Name,
    [property: Option("--to", help: "New file stem.", Effect = ParamEffect.Write)] string To);

/// <summary>Deletes one local Terraria world after --yes.</summary>
[Command("re.product/terraria.worlds.delete", Summary = "Delete a local Terraria world",
    Examples = new[] { "rl terraria worlds delete Main --yes" })]
public sealed class TerrariaWorldDeleteCommand(ITerrariaOperations service)
    : ProductCommand<ITerrariaOperations, TerrariaWorldDeleteInput>(
        service, "terraria.worlds.delete");

/// <summary>Input for deleting a world.</summary>
public sealed record TerrariaWorldDeleteInput(
    [property: Argument("name")] string Name,
    [property: Flag("--yes", Effect = ParamEffect.Delete)] bool Yes = false);

/// <summary>Lists local Terraria player files.</summary>
[Command("re.product/terraria.players.list", Summary = "List local Terraria players",
    PayloadType = "TerrariaLocalListView",
    Examples = new[] { "rl terraria players list" })]
public sealed class TerrariaPlayersCommand(ITerrariaOperations service)
    : ProductCommand<ITerrariaOperations, TerrariaPlayersInput>(service, "terraria.players.list");

/// <summary>Input for the player listing.</summary>
public sealed record TerrariaPlayersInput();

/// <summary>Renames one local Terraria player.</summary>
[Command("re.product/terraria.players.rename", Summary = "Rename a local Terraria player",
    Examples = new[] { "rl terraria players rename Alex --to Steve" })]
public sealed class TerrariaPlayerRenameCommand(ITerrariaOperations service)
    : ProductCommand<ITerrariaOperations, TerrariaPlayerRenameInput>(
        service, "terraria.players.rename");

/// <summary>Input for renaming a player.</summary>
public sealed record TerrariaPlayerRenameInput(
    [property: Argument("name")] string Name,
    [property: Option("--to", help: "New file stem.", Effect = ParamEffect.Write)] string To);

/// <summary>Deletes one local Terraria player after --yes.</summary>
[Command("re.product/terraria.players.delete", Summary = "Delete a local Terraria player",
    Examples = new[] { "rl terraria players delete Alex --yes" })]
public sealed class TerrariaPlayerDeleteCommand(ITerrariaOperations service)
    : ProductCommand<ITerrariaOperations, TerrariaPlayerDeleteInput>(
        service, "terraria.players.delete");

/// <summary>Input for deleting a player.</summary>
public sealed record TerrariaPlayerDeleteInput(
    [property: Argument("name")] string Name,
    [property: Flag("--yes", Effect = ParamEffect.Delete)] bool Yes = false);

/// <summary>Reads tModLoader's server configuration without starting the server.</summary>
[Command("re.product/terraria.server.config", Summary = "Show tModLoader server configuration",
    Examples = new[] { "rl terraria server config" })]
public sealed class TerrariaServerConfigCommand(ITerrariaOperations service)
    : ProductCommand<ITerrariaOperations, TerrariaServerConfigInput>(
        service, "terraria.server.config");

/// <summary>Input for the server config read.</summary>
public sealed record TerrariaServerConfigInput();

/// <summary>Shows the exact tModLoader server command without starting it.</summary>
[Command("re.product/terraria.server.command", Summary = "Show the tModLoader server command",
    Execution = CommandExecution.ReadOnly,
    Examples = new[] { "rl terraria server command" })]
public sealed class TerrariaServerCommandCommand(ITerrariaOperations service)
    : ProductCommand<ITerrariaOperations, TerrariaServerCommandInput>(
        service, "terraria.server.command");

/// <summary>Input for the server command preview.</summary>
public sealed record TerrariaServerCommandInput();

/// <summary>Shows the tail of the most recent tModLoader log.</summary>
[Command("re.product/terraria.logs", Summary = "Show recent tModLoader logs",
    Examples = new[] { "rl terraria logs", "rl terraria logs --lines 100" })]
public sealed class TerrariaLogsCommand(ITerrariaOperations service)
    : ProductCommand<ITerrariaOperations, TerrariaLogsInput>(service, "terraria.logs");

/// <summary>Input for the log tail.</summary>
public sealed record TerrariaLogsInput(
    [property: Option("--lines", help: "Lines to show, 1-500; defaults to 200.")]
    int? Lines = null);

/// <summary>Exports the enabled mod set as a small JSON modpack.</summary>
[Command("re.product/terraria.mods.export", Summary = "Export enabled tModLoader mods",
    Execution = CommandExecution.LongRunning,
    Examples = new[] { "rl terraria mods export ./mods.tmodpack --allow-write" })]
public sealed class TerrariaModsExportCommand(ITerrariaOperations service)
    : ProductCommand<ITerrariaOperations, TerrariaModsExportInput>(
        service, "terraria.mods.export");

/// <summary>Input for modpack export.</summary>
public sealed record TerrariaModsExportInput(
    [property: Argument("file", help: "Destination .tmodpack file.", Control = ParamControl.File)] string File,
    [property: Flag("--allow-write", help: "Write the modpack file.",
        Effect = ParamEffect.Write)]
    bool AllowWrite = false);

/// <summary>Enables mods from a modpack when their files are already installed.</summary>
[Command("re.product/terraria.mods.import", Summary = "Import a tModLoader modpack",
    Execution = CommandExecution.LongRunning,
    Examples = new[] { "rl terraria mods import ./mods.tmodpack --allow-write" })]
public sealed class TerrariaModsImportCommand(ITerrariaOperations service)
    : ProductCommand<ITerrariaOperations, TerrariaModsImportInput>(
        service, "terraria.mods.import");

/// <summary>Input for modpack import.</summary>
public sealed record TerrariaModsImportInput(
    [property: Argument("file", help: "Source .tmodpack file.", Control = ParamControl.File)] string File,
    [property: Flag("--allow-write", help: "Rewrite enabled.json from the modpack.",
        Effect = ParamEffect.Write)]
    bool AllowWrite = false);

/// <summary>Refreshes every installed Workshop mod through Steam.</summary>
[Command("re.product/terraria.mods.update", Summary = "Refresh installed tModLoader Workshop mods",
    Execution = CommandExecution.LongRunning,
    Description =
        "Asks Steam to re-download every Workshop item currently installed, waits for each item "
        + "to settle, and re-enables the resulting mods. Downloading an item this way does not "
        + "create a Steam subscription and does not enable Steam auto-update; run this command "
        + "when you want a refresh.",
    Examples = new[] { "rl terraria mods update --allow-sources --allow-launch" })]
public sealed class TerrariaModsUpdateCommand(ITerrariaOperations service)
    : ProductCommand<ITerrariaOperations, TerrariaModsUpdateInput>(
        service, "terraria.mods.update");

/// <summary>Input for updating installed Workshop mods.</summary>
public sealed record TerrariaModsUpdateInput(
    [property: Flag("--allow-sources", help:
        "Allow the public mod catalog and Steam Workshop download.",
        Effect = ParamEffect.Network)]
    bool AllowSources = false,
    [property: Flag("--allow-launch", help:
        "Allow starting the Steam client to perform the download.",
        Effect = ParamEffect.Process)]
    bool AllowLaunch = false);

/// <summary>Enables one installed mod.</summary>
[Command("re.product/terraria.mods.enable", Summary = "Enable a tModLoader mod",
    Examples = new[] { "rl terraria mods enable CalamityMod" })]
public sealed class TerrariaModsEnableCommand(ITerrariaOperations service)
    : ProductCommand<ITerrariaOperations, TerrariaModsEnableInput>(
        service, "terraria.mods.enable");

/// <summary>Input for enabling a mod.</summary>
public sealed record TerrariaModsEnableInput(
    [property: Argument("mod", help: "The mod's internal name.")]
    string Mod);

/// <summary>Disables one installed mod without deleting Steam content.</summary>
[Command("re.product/terraria.mods.disable", Summary = "Disable a tModLoader mod",
    Examples = new[] { "rl terraria mods disable CalamityMod" })]
public sealed class TerrariaModsDisableCommand(ITerrariaOperations service)
    : ProductCommand<ITerrariaOperations, TerrariaModsDisableInput>(
        service, "terraria.mods.disable");

/// <summary>Input for disabling a mod.</summary>
public sealed record TerrariaModsDisableInput(
    [property: Argument("mod", help: "The mod's internal name.")]
    string Mod);

/// <summary>Adds the Terraria commands to a plugin.</summary>
public static class TerrariaCommandRegistration
{
    /// <summary>Registers status, Steam install/play and mod management.</summary>
    public static void AddTerrariaCommands(this IPluginBuilder builder)
    {
        builder.AddCommand<TerrariaStatusCommand, TerrariaStatusInput, ProductCommandResult>();
        builder.AddCommand<TerrariaInstallCommand, TerrariaInstallInput, ProductCommandResult>();
        builder.AddCommand<TerrariaPlayCommand, TerrariaPlayInput, ProductCommandResult>();
        builder.AddCommand<TerrariaModsListCommand, TerrariaModsListInput, ProductCommandResult>();
        builder.AddCommand<TerrariaModsSearchCommand, TerrariaModsSearchInput, ProductCommandResult>();
        builder.AddCommand<TerrariaModsInstallCommand, TerrariaModsInstallInput, ProductCommandResult>();
        builder.AddCommand<TerrariaModsUpdateCommand, TerrariaModsUpdateInput, ProductCommandResult>();
        builder.AddCommand<TerrariaWorldsCommand, TerrariaWorldsInput, ProductCommandResult>();
        builder.AddCommand<TerrariaPlayersCommand, TerrariaPlayersInput, ProductCommandResult>();
        builder.AddCommand<TerrariaWorldRenameCommand, TerrariaWorldRenameInput, ProductCommandResult>();
        builder.AddCommand<TerrariaWorldDeleteCommand, TerrariaWorldDeleteInput, ProductCommandResult>();
        builder.AddCommand<TerrariaPlayerRenameCommand, TerrariaPlayerRenameInput, ProductCommandResult>();
        builder.AddCommand<TerrariaPlayerDeleteCommand, TerrariaPlayerDeleteInput, ProductCommandResult>();
        builder.AddCommand<TerrariaServerConfigCommand, TerrariaServerConfigInput, ProductCommandResult>();
        builder.AddCommand<TerrariaServerCommandCommand, TerrariaServerCommandInput, ProductCommandResult>();
        builder.AddCommand<TerrariaLogsCommand, TerrariaLogsInput, ProductCommandResult>();
        builder.AddCommand<TerrariaModsExportCommand, TerrariaModsExportInput, ProductCommandResult>();
        builder.AddCommand<TerrariaModsImportCommand, TerrariaModsImportInput, ProductCommandResult>();
        builder.AddCommand<TerrariaModsEnableCommand, TerrariaModsEnableInput, ProductCommandResult>();
        builder.AddCommand<TerrariaModsDisableCommand, TerrariaModsDisableInput, ProductCommandResult>();
    }
}
