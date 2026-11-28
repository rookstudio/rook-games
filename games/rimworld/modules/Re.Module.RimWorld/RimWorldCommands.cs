using Re.Abi;
using Re.Cli.Commands.Product;
using Re.Contracts.Commands;
using Re.Eco.RimWorld;

namespace Re.Module.RimWorld;

/// <summary>RimWorld use cases exposed to the separate <c>rl rimworld</c> surface.</summary>
public interface IRimWorldOperations : IProductOperations;

/// <summary>Shows the local install, configuration root and mod counts.</summary>
[Command("re.product/rimworld.status", Summary = "Show RimWorld status",
    PayloadType = "RimWorldStatus",
    Examples = new[] { "rl rimworld status" })]
public sealed class RimWorldStatusCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldStatusInput>(service, "rimworld.status");

/// <summary>Input for the status read.</summary>
public sealed record RimWorldStatusInput();

/// <summary>Persists or clears explicit game and configuration directories.</summary>
[Command("re.product/rimworld.setup", Summary = "Point the launcher at a RimWorld install",
    PayloadType = "RimWorldSetupView",
    Description =
        "Saves an explicit game directory and, optionally, a configuration directory. This is the "
        + "non-Steam path: a GOG or manually unpacked install works without a store. Deployment "
        + "settings RL_RIMWORLD_DIR and RL_RIMWORLD_CONFIG remain read-only fallbacks.",
    Examples = new[]
    {
        "rl rimworld setup --game-dir ~/GOG Games/RimWorld",
        "rl rimworld setup --config-dir ~/.config/unity3d/Ludeon Studios/RimWorld by Ludeon Studios",
        "rl rimworld setup --clear",
    })]
public sealed class RimWorldSetupCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldSetupInput>(service, "rimworld.setup");

/// <summary>Input for setup.</summary>
public sealed record RimWorldSetupInput(
    [property: Option("--game-dir", help: "Folder containing Data/Core and the game executable.",
        Effect = ParamEffect.Write, Control = ParamControl.Directory)] string? GameDir = null,
    [property: Option("--config-dir", help: "Folder containing Config/ModsConfig.xml.",
        Effect = ParamEffect.Write, Control = ParamControl.Directory)] string? ConfigDir = null,
    [property: Flag("--clear", help: "Remove explicit overrides and fall back to settings/known paths.",
        Effect = ParamEffect.Write)] bool Clear = false);

/// <summary>Previews or starts the native game process.</summary>
[Command("re.product/rimworld.play", Summary = "Play RimWorld",
    PayloadType = "RimWorldPlayView",
    Execution = CommandExecution.ExternalHandoff,
    Description =
        "Starts RimWorld directly from its install directory, without Steam. With --allow-launch "
        + "the process is handed off; without it the command only prints the exact launch. Steam is "
        + "used only when the install came from Steam and no native executable exists.",
    Examples = new[]
    {
        "rl rimworld play",
        "rl rimworld play --allow-launch",
        "rl rimworld play --allow-launch --args \"-quicktest\"",
    })]
public sealed class RimWorldPlayCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldPlayInput>(service, "rimworld.play");

/// <summary>Input for Play.</summary>
public sealed record RimWorldPlayInput(
    [property: Flag("--allow-launch", help: "Actually start RimWorld; without it the command only previews.",
        Effect = ParamEffect.Process)] bool AllowLaunch = false,
    [property: Option("--args", help: "Extra arguments passed to the game executable.")]
    string? Args = null);

/// <summary>Lists active mods, or every installed mod with --all.</summary>
[Command("re.product/rimworld.mods.list", Summary = "List RimWorld mods",
    PayloadType = "RimWorldModsView",
    Examples = new[] { "rl rimworld mods list", "rl rimworld mods list --all" })]
public sealed class RimWorldModsListCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldModsListInput>(service, "rimworld.mods.list");

/// <summary>Input for the mod listing.</summary>
public sealed record RimWorldModsListInput(
    [property: Flag("--all", help: "Include inactive mods.")] bool All = false);

/// <summary>Searches installed mods by name, author or package id.</summary>
[Command("re.product/rimworld.mods.search", Summary = "Search installed RimWorld mods",
    PayloadType = "RimWorldModsView",
    Examples = new[] { "rl rimworld mods search harmony", "rl rimworld mods search core --limit 5" })]
public sealed class RimWorldModsSearchCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldModsSearchInput>(service, "rimworld.mods.search");

/// <summary>Input for mod search.</summary>
public sealed record RimWorldModsSearchInput(
    [property: Argument("query", help: "Text matched against name, author and package id.")]
    string Query,
    [property: Option("--limit", help: "Maximum results, 1-500.")] int? Limit = null);

/// <summary>Enables comma-separated package ids and writes ModsConfig.xml immediately.</summary>
[Command("re.product/rimworld.mods.enable", Summary = "Enable RimWorld mods",
    PayloadType = "RimWorldModsView",
    Description =
        "Adds the named package ids to activeMods and rewrites only that list. The change is "
        + "reversible with mods disable; RimWorld must be closed.",
    Examples = new[] { "rl rimworld mods enable brrainz.harmony,author.mod" })]
public sealed class RimWorldModsEnableCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldModsToggleInput>(service, "rimworld.mods.enable");

/// <summary>Disables comma-separated package ids.</summary>
[Command("re.product/rimworld.mods.disable", Summary = "Disable RimWorld mods",
    PayloadType = "RimWorldModsView",
    Examples = new[] { "rl rimworld mods disable author.mod" })]
public sealed class RimWorldModsDisableCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldModsToggleInput>(service, "rimworld.mods.disable");

/// <summary>Input for enabling or disabling mods.</summary>
public sealed record RimWorldModsToggleInput(
    [property: Argument("mods", help: "Comma-separated package ids.")] string Mods);

/// <summary>Computes RimWorld's load order, previewing by default.</summary>
[Command("re.product/rimworld.mods.sort", Summary = "Preview or apply a RimWorld load order",
    PayloadType = "RimWorldSortView",
    Description =
        "Sorts active mods with official content pinned first, then Harmony and Prepatcher, then "
        + "modDependencies and loadAfter/loadBefore edges. Never writes by default. --apply writes; "
        + "a cycle or missing dependency refuses unless --force is also passed; a running game "
        + "always refuses.",
    Examples = new[]
    {
        "rl rimworld mods sort",
        "rl rimworld mods sort --apply",
        "rl rimworld mods sort --apply --force",
    })]
public sealed class RimWorldSortCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldSortInput>(service, "rimworld.mods.sort");

/// <summary>Input for sorting.</summary>
public sealed record RimWorldSortInput(
    [property: Flag("--apply", help: "Write the computed order to ModsConfig.xml.",
        Effect = ParamEffect.Write)] bool Apply = false,
    [property: Flag("--force", help: "Write even when a cycle or missing dependency was found.",
        Effect = ParamEffect.Write)] bool Force = false);

/// <summary>Validates active mods, versions, duplicates and ordering.</summary>
[Command("re.product/rimworld.mods.validate", Summary = "Validate active RimWorld mods",
    PayloadType = "RimWorldValidationView",
    Execution = CommandExecution.ReadOnly,
    Examples = new[] { "rl rimworld mods validate" })]
public sealed class RimWorldValidateCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldValidateInput>(service, "rimworld.mods.validate");

/// <summary>Input for validation.</summary>
public sealed record RimWorldValidateInput();

/// <summary>Imports one mod directory or zip into the game's Mods folder.</summary>
[Command("re.product/rimworld.mods.import", Summary = "Import a RimWorld mod",
    PayloadType = "RimWorldImportView",
    Description =
        "Copies a mod folder or extracts a .zip into the game's Mods directory. A wrapper directory "
        + "is allowed; an existing target is never overwritten; absolute, traversal and link zip "
        + "entries are rejected. --yes is required.",
    Examples = new[]
    {
        "rl rimworld mods import ./MyMod --yes",
        "rl rimworld mods import ./MyMod.zip --name MyMod --yes",
    })]
public sealed class RimWorldImportCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldImportInput>(service, "rimworld.mods.import");

/// <summary>Input for mod import.</summary>
public sealed record RimWorldImportInput(
    [property: Argument("path", help: "Mod directory or .zip archive.", Control = ParamControl.File)]
    string Path,
    [property: Option("--name", help: "Target directory name under Mods.")] string? Name = null,
    [property: Flag("--yes", help: "Confirm writing into the game's Mods folder.",
        Effect = ParamEffect.Write)] bool Yes = false);

/// <summary>Lists saved load-order profiles.</summary>
[Command("re.product/rimworld.profiles.list", Summary = "List RimWorld profiles",
    PayloadType = "RimWorldProfilesView",
    Execution = CommandExecution.ReadOnly,
    Examples = new[] { "rl rimworld profiles list" })]
public sealed class RimWorldProfilesListCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldProfilesListInput>(service, "rimworld.profiles.list");

/// <summary>Input for the profile listing.</summary>
public sealed record RimWorldProfilesListInput();

/// <summary>Captures the current active mod list as a named profile.</summary>
[Command("re.product/rimworld.profiles.save", Summary = "Save a RimWorld profile",
    PayloadType = "RimWorldProfileView",
    Examples = new[]
    {
        "rl rimworld profiles save vanilla",
        "rl rimworld profiles save vanilla --overwrite",
    })]
public sealed class RimWorldProfileSaveCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldProfileSaveInput>(service, "rimworld.profiles.save");

/// <summary>Input for saving a profile.</summary>
public sealed record RimWorldProfileSaveInput(
    [property: Argument("name", help: "Profile name; one path segment.")] string Name,
    [property: Flag("--overwrite", help: "Replace an existing profile.",
        Effect = ParamEffect.Write)] bool Overwrite = false);

/// <summary>Applies a profile through the guarded ModsConfig writer.</summary>
[Command("re.product/rimworld.profiles.apply", Summary = "Apply a RimWorld profile",
    PayloadType = "RimWorldProfileView",
    Examples = new[] { "rl rimworld profiles apply vanilla --yes" })]
public sealed class RimWorldProfileApplyCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldProfileApplyInput>(service, "rimworld.profiles.apply");

/// <summary>Input for applying a profile.</summary>
public sealed record RimWorldProfileApplyInput(
    [property: Argument("name", help: "Stored profile name.")] string Name,
    [property: Flag("--yes", help: "Confirm rewriting ModsConfig.xml.",
        Effect = ParamEffect.Write)] bool Yes = false);

/// <summary>Deletes a stored profile.</summary>
[Command("re.product/rimworld.profiles.delete", Summary = "Delete a RimWorld profile",
    PayloadType = "RimWorldProfileView",
    Examples = new[] { "rl rimworld profiles delete vanilla --yes" })]
public sealed class RimWorldProfileDeleteCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldProfileDeleteInput>(service, "rimworld.profiles.delete");

/// <summary>Input for deleting a profile.</summary>
public sealed record RimWorldProfileDeleteInput(
    [property: Argument("name", help: "Stored profile name.")] string Name,
    [property: Flag("--yes", help: "Confirm deleting the profile file.",
        Effect = ParamEffect.Delete)] bool Yes = false);

/// <summary>Exports a stored profile to a JSON path.</summary>
[Command("re.product/rimworld.profiles.export", Summary = "Export a RimWorld profile",
    PayloadType = "RimWorldProfileView",
    Examples = new[] { "rl rimworld profiles export vanilla ./vanilla.json --yes" })]
public sealed class RimWorldProfileExportCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldProfileExportInput>(service, "rimworld.profiles.export");

/// <summary>Input for exporting a profile.</summary>
public sealed record RimWorldProfileExportInput(
    [property: Argument("name", position: 0, help: "Stored profile name.")] string Name,
    [property: Argument("path", position: 1, help: "Destination JSON file.",
        Control = ParamControl.File)] string Path,
    [property: Flag("--yes", help: "Confirm writing the destination file.",
        Effect = ParamEffect.Write)] bool Yes = false);

/// <summary>Imports a profile JSON file into the launcher's profile directory.</summary>
[Command("re.product/rimworld.profiles.import", Summary = "Import a RimWorld profile",
    PayloadType = "RimWorldProfileView",
    Examples = new[]
    {
        "rl rimworld profiles import ./vanilla.json",
        "rl rimworld profiles import ./vanilla.json --name shared --overwrite",
    })]
public sealed class RimWorldProfileImportCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldProfileImportInput>(service, "rimworld.profiles.import");

/// <summary>Input for importing a profile.</summary>
public sealed record RimWorldProfileImportInput(
    [property: Argument("path", help: "Profile JSON file.", Control = ParamControl.File)] string Path,
    [property: Option("--name", help: "Store the profile under this name.")] string? Name = null,
    [property: Flag("--overwrite", help: "Replace an existing profile.",
        Effect = ParamEffect.Write)] bool Overwrite = false);

/// <summary>Adds the RimWorld commands to a plugin.</summary>
public static class RimWorldCommandRegistration
{
    /// <summary>Registers status, setup, play, mods and profile commands.</summary>
    public static void AddRimWorldCommands(this IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddCommand<RimWorldStatusCommand, RimWorldStatusInput, ProductCommandResult>();
        builder.AddCommand<RimWorldSetupCommand, RimWorldSetupInput, ProductCommandResult>();
        builder.AddCommand<RimWorldPlayCommand, RimWorldPlayInput, ProductCommandResult>();
        builder.AddCommand<RimWorldModsListCommand, RimWorldModsListInput, ProductCommandResult>();
        builder.AddCommand<RimWorldModsSearchCommand, RimWorldModsSearchInput, ProductCommandResult>();
        builder.AddCommand<RimWorldModsEnableCommand, RimWorldModsToggleInput, ProductCommandResult>();
        builder.AddCommand<RimWorldModsDisableCommand, RimWorldModsToggleInput, ProductCommandResult>();
        builder.AddCommand<RimWorldSortCommand, RimWorldSortInput, ProductCommandResult>();
        builder.AddCommand<RimWorldValidateCommand, RimWorldValidateInput, ProductCommandResult>();
        builder.AddCommand<RimWorldImportCommand, RimWorldImportInput, ProductCommandResult>();
        builder.AddCommand<RimWorldProfilesListCommand, RimWorldProfilesListInput, ProductCommandResult>();
        builder.AddCommand<RimWorldProfileSaveCommand, RimWorldProfileSaveInput, ProductCommandResult>();
        builder.AddCommand<RimWorldProfileApplyCommand, RimWorldProfileApplyInput, ProductCommandResult>();
        builder.AddCommand<RimWorldProfileDeleteCommand, RimWorldProfileDeleteInput, ProductCommandResult>();
        builder.AddCommand<RimWorldProfileExportCommand, RimWorldProfileExportInput, ProductCommandResult>();
        builder.AddCommand<RimWorldProfileImportCommand, RimWorldProfileImportInput, ProductCommandResult>();
    }
}
