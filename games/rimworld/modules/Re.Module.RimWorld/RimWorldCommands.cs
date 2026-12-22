using Re.Abi;
using Re.Contracts.Commands;
using Re.Eco.RimWorld;

namespace Re.Module.RimWorld;

/// <summary>RimWorld use cases exposed to the separate <c>rl rimworld</c> surface.</summary>
public interface IRimWorldOperations : IProductOperations;

/// <summary>Shows the local install, configuration root and mod counts.</summary>
[Payload(typeof(RimWorldStatus))]
[Command("re.product/rimworld.status", Summary = "Show RimWorld status",
    Examples = new[] { "rl rimworld status" })]
public sealed class RimWorldStatusCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldStatusInput>(service, "rimworld.status");

/// <summary>Input for the status read.</summary>
public sealed record RimWorldStatusInput();

/// <summary>Persists or clears explicit game and configuration directories.</summary>
[Payload(typeof(RimWorldSetupView))]
[Command("re.product/rimworld.setup", Summary = "Point the launcher at a RimWorld install",
    Description =
        "Saves an explicit game directory and, optionally, a configuration directory. This is the "
        + "non-Steam path: a GOG or manually unpacked install works without a store. Deployment "
        + "settings RL_RIMWORLD_DIR and RL_RIMWORLD_CONFIG remain read-only fallbacks; when either "
        + "is configured, setup keeps the selected path inside that granted root.",
    Examples = new[]
    {
        "rl rimworld setup --game-dir \"$HOME/GOG Games/RimWorld\"",
        "rl rimworld setup --config-dir \"$HOME/.config/unity3d/Ludeon Studios/RimWorld by Ludeon Studios\"",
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
[Payload(typeof(RimWorldPlayView))]
[Command("re.product/rimworld.play", Summary = "Play RimWorld",
    Execution = CommandExecution.ExternalHandoff,
    Description =
        "Starts RimWorld directly from its install directory. With --allow-launch the process is "
        + "handed off; without it the command only prints the exact launch. --steam hands a "
        + "Steam-owned install to the Steam client even when a native executable exists. Steam is "
        + "also used automatically when the install came from Steam and no native executable exists.",
    Examples = new[]
    {
        "rl rimworld play",
        "rl rimworld play --allow-launch",
        "rl rimworld play --allow-launch --steam",
        "rl rimworld play --allow-launch --args \"-quicktest\"",
    })]
public sealed class RimWorldPlayCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldPlayInput>(service, "rimworld.play");

/// <summary>Input for Play.</summary>
public sealed record RimWorldPlayInput(
    [property: Flag("--allow-launch", help: "Actually start RimWorld; without it the command only previews.",
        Effect = ParamEffect.Process)] bool AllowLaunch = false,
    [property: Flag("--sort", help: "Apply a clean load order before starting the game.",
        Effect = ParamEffect.Write)] bool Sort = false,
    [property: Flag("--steam", help: "Launch a Steam-owned install through the Steam client.",
        Effect = ParamEffect.Process)] bool Steam = false,
    [property: Option("--args", help: "Extra arguments passed to the game executable.")]
    string? Args = null);

/// <summary>Lists active mods, or every installed mod with --all.</summary>
[Payload(typeof(RimWorldModsView))]
[Command("re.product/rimworld.mods.list", Summary = "List RimWorld mods",
    Examples = new[] { "rl rimworld mods list", "rl rimworld mods list --all" })]
public sealed class RimWorldModsListCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldModsListInput>(service, "rimworld.mods.list");

/// <summary>Input for the mod listing.</summary>
public sealed record RimWorldModsListInput(
    [property: Flag("--all", help: "Include inactive mods.")] bool All = false);

/// <summary>Searches installed mods by name, author or package id.</summary>
[Payload(typeof(RimWorldModsView))]
[Command("re.product/rimworld.mods.search", Summary = "Search installed RimWorld mods",
    Examples = new[] { "rl rimworld mods search harmony", "rl rimworld mods search core --limit 5" })]
public sealed class RimWorldModsSearchCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldModsSearchInput>(service, "rimworld.mods.search");

/// <summary>Input for mod search.</summary>
public sealed record RimWorldModsSearchInput(
    [property: Argument("query", help: "Text matched against name, author and package id.")]
    string Query,
    [property: Option("--limit", help: "Maximum results, 1-500.")] int? Limit = null);

/// <summary>Enables comma-separated package ids and writes ModsConfig.xml immediately.</summary>
[Payload(typeof(RimWorldModsView))]
[Command("re.product/rimworld.mods.enable", Summary = "Enable RimWorld mods",
    Description =
        "Adds the named package ids to activeMods and rewrites only that list. The change is "
        + "reversible with mods disable; RimWorld must be closed.",
    Examples = new[] { "rl rimworld mods enable brrainz.harmony,author.mod" })]
public sealed class RimWorldModsEnableCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldModsToggleInput>(service, "rimworld.mods.enable");

/// <summary>Disables comma-separated package ids.</summary>
[Payload(typeof(RimWorldModsView))]
[Command("re.product/rimworld.mods.disable", Summary = "Disable RimWorld mods",
    Examples = new[] { "rl rimworld mods disable author.mod" })]
public sealed class RimWorldModsDisableCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldModsToggleInput>(service, "rimworld.mods.disable");

/// <summary>Input for enabling or disabling mods.</summary>
public sealed record RimWorldModsToggleInput(
    [property: Argument("mods", help: "Comma-separated package ids.")] string Mods);

/// <summary>Computes RimWorld's load order, previewing by default.</summary>
[Payload(typeof(RimWorldSortView))]
[Command("re.product/rimworld.mods.sort", Summary = "Preview or apply a RimWorld load order",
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
[Payload(typeof(RimWorldValidationView))]
[Command("re.product/rimworld.mods.validate", Summary = "Validate active RimWorld mods",
    Execution = CommandExecution.ReadOnly,
    Examples = new[] { "rl rimworld mods validate" })]
public sealed class RimWorldValidateCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldValidateInput>(service, "rimworld.mods.validate");

/// <summary>Input for validation.</summary>
public sealed record RimWorldValidateInput();

/// <summary>Imports one mod directory or zip into the game's Mods folder.</summary>
[Payload(typeof(RimWorldImportView))]
[Command("re.product/rimworld.mods.import", Summary = "Import a RimWorld mod",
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

/// <summary>Reports missing, inactive and satisfied dependencies for installed mods.</summary>
[Payload(typeof(RimWorldDependencyView))]
[Command("re.product/rimworld.mods.deps", Summary = "Inspect RimWorld mod dependencies",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Reports every dependency the installed mods declare, split into missing, inactive and "
        + "satisfied. A dependency with a steamWorkshopUrl names the install command that fetches it.",
    Examples = new[] { "rl rimworld mods deps", "rl rimworld mods deps --all" })]
public sealed class RimWorldModsDepsCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldModsDepsInput>(service, "rimworld.mods.deps");

/// <summary>Input for the dependency report.</summary>
public sealed record RimWorldModsDepsInput(
    [property: Flag("--all", help: "Include dependencies of inactive mods.")] bool All = false);

/// <summary>Lists community and user sorting rules.</summary>
[Payload(typeof(RimWorldRulesView))]
[Command("re.product/rimworld.rules.list", Summary = "List RimWorld sorting rules",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Lists the RimPy/RimSort-compatible community and user rules loaded from the launcher's "
        + "RimWorld data root. By default only rules for installed mods are shown.",
    Examples = new[] { "rl rimworld rules list", "rl rimworld rules list --all" })]
public sealed class RimWorldRulesListCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldRulesListInput>(service, "rimworld.rules.list");

/// <summary>Input for the rules listing.</summary>
public sealed record RimWorldRulesListInput(
    [property: Flag("--all", help: "Include rules for mods that are not installed.")] bool All = false);

/// <summary>Validates and imports a RimPy/RimSort rules file.</summary>
[Payload(typeof(RimWorldRulesImportView))]
[Command("re.product/rimworld.rules.import", Summary = "Import RimWorld sorting rules",
    Description =
        "Validates a communityRules.json or userRules.json file and copies it into the launcher's "
        + "RimWorld data root. --user writes userRules.json; the default writes communityRules.json.",
    Examples = new[]
    {
        "rl rimworld rules import ./communityRules.json --yes",
        "rl rimworld rules import ./userRules.json --user --yes",
    })]
public sealed class RimWorldRulesImportCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldRulesImportInput>(service, "rimworld.rules.import");

/// <summary>Input for the rules import.</summary>
public sealed record RimWorldRulesImportInput(
    [property: Argument("path", help: "RimPy/RimSort rules JSON file.", Control = ParamControl.File)]
    string Path,
    [property: Flag("--user", help: "Write userRules.json instead of communityRules.json.",
        Effect = ParamEffect.Write)] bool User = false,
    [property: Flag("--overwrite", help: "Replace an existing rules file.",
        Effect = ParamEffect.Write)] bool Overwrite = false,
    [property: Flag("--yes", help: "Confirm writing into launcher data.",
        Effect = ParamEffect.Write)] bool Yes = false);

/// <summary>Lists saved load-order profiles.</summary>
[Payload(typeof(RimWorldProfilesView))]
[Command("re.product/rimworld.profiles.list", Summary = "List RimWorld profiles",
    Execution = CommandExecution.ReadOnly,
    Examples = new[] { "rl rimworld profiles list" })]
public sealed class RimWorldProfilesListCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldProfilesListInput>(service, "rimworld.profiles.list");

/// <summary>Input for the profile listing.</summary>
public sealed record RimWorldProfilesListInput();

/// <summary>Captures the current active mod list as a named profile.</summary>
[Payload(typeof(RimWorldProfileView))]
[Command("re.product/rimworld.profiles.save", Summary = "Save a RimWorld profile",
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
[Payload(typeof(RimWorldProfileView))]
[Command("re.product/rimworld.profiles.apply", Summary = "Apply a RimWorld profile",
    Examples = new[] { "rl rimworld profiles apply vanilla --yes" })]
public sealed class RimWorldProfileApplyCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldProfileApplyInput>(service, "rimworld.profiles.apply");

/// <summary>Input for applying a profile.</summary>
public sealed record RimWorldProfileApplyInput(
    [property: Argument("name", help: "Stored profile name.")] string Name,
    [property: Flag("--yes", help: "Confirm rewriting ModsConfig.xml.",
        Effect = ParamEffect.Write)] bool Yes = false);

/// <summary>Deletes a stored profile.</summary>
[Payload(typeof(RimWorldProfileView))]
[Command("re.product/rimworld.profiles.delete", Summary = "Delete a RimWorld profile",
    Examples = new[] { "rl rimworld profiles delete vanilla --yes" })]
public sealed class RimWorldProfileDeleteCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldProfileDeleteInput>(service, "rimworld.profiles.delete");

/// <summary>Input for deleting a profile.</summary>
public sealed record RimWorldProfileDeleteInput(
    [property: Argument("name", help: "Stored profile name.")] string Name,
    [property: Flag("--yes", help: "Confirm deleting the profile file.",
        Effect = ParamEffect.Delete)] bool Yes = false);

/// <summary>Exports a stored profile to a JSON path.</summary>
[Payload(typeof(RimWorldProfileView))]
[Command("re.product/rimworld.profiles.export", Summary = "Export a RimWorld profile",
    Examples = new[] { "rl rimworld profiles export vanilla ./vanilla.json --yes" })]
public sealed class RimWorldProfileExportCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldProfileExportInput>(service, "rimworld.profiles.export");

/// <summary>Input for exporting a profile.</summary>
public sealed record RimWorldProfileExportInput(
    [property: Argument("name", position: 0, help: "Stored profile name.")] string Name,
    [property: Argument("path", position: 1, help: "Destination JSON or ModsConfig.xml file.",
        Effect = ParamEffect.Write, Control = ParamControl.File)] string Path,
    [property: Flag("--yes", help: "Confirm writing the destination file.",
        Effect = ParamEffect.Write)] bool Yes = false);

/// <summary>Imports a profile JSON file into the launcher's profile directory.</summary>
[Payload(typeof(RimWorldProfileView))]
[Command("re.product/rimworld.profiles.import", Summary = "Import a RimWorld profile",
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

/// <summary>Installs Workshop content through the Steam client's undocumented download command.
/// It is opt-in, explicitly consented and not a subscription.</summary>
[Payload(typeof(RimWorldModsView))]
[Command("re.product/rimworld.mods.install", Summary = "Install RimWorld Workshop mods",
    Execution = CommandExecution.LongRunning,
    Description =
        "Resolves each Workshop id or link, asks the Steam client to download it, waits for a "
        + "settled About.xml and records the package id it became. Steam owns the content; the "
        + "launcher never subscribes, never downloads from a third-party host and never writes a "
        + "game file. --enable also adds the package ids to the active set once the download "
        + "settles.",
    Examples = new[]
    {
        "rl rimworld mods install 2557224146 --allow-launch",
        "rl rimworld mods install https://steamcommunity.com/sharedfiles/filedetails/?id=2557224146 --enable --allow-launch",
    })]
public sealed class RimWorldWorkshopInstallCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldWorkshopInstallInput>(
        service, "rimworld.mods.install");

/// <summary>Input for a Workshop install.</summary>
public sealed record RimWorldWorkshopInstallInput(
    [property: Argument("ids", help: "Workshop ids or Steam Community links, comma-separated.")]
    string Ids,
    [property: Flag("--enable", help: "Enable the installed package ids after the download.",
        Effect = ParamEffect.Write)] bool Enable = false,
    [property: Flag("--deps", help: "Also download dependencies that declare a steamWorkshopUrl.",
        Effect = ParamEffect.Process)] bool Deps = false,
    [property: Flag("--allow-launch", help: "Allow the Steam client to be started for the download.",
        Effect = ParamEffect.Process)] bool AllowLaunch = false);

/// <summary>Refreshes every recorded Workshop item Steam reports as a different build.</summary>
[Payload(typeof(RimWorldModsView))]
[Command("re.product/rimworld.mods.update", Summary = "Refresh RimWorld Workshop mods",
    Execution = CommandExecution.LongRunning,
    Description =
        "Compares every recorded Workshop item with Steam's own publication stamp and re-downloads "
        + "the ones Steam reports as a different build. No network call and no third-party host.",
    Examples = new[] { "rl rimworld mods update --allow-launch" })]
public sealed class RimWorldWorkshopUpdateCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldWorkshopUpdateInput>(
        service, "rimworld.mods.update");

/// <summary>Input for a Workshop refresh.</summary>
public sealed record RimWorldWorkshopUpdateInput(
    [property: Flag("--allow-launch", help: "Allow the Steam client to be started for the download.",
        Effect = ParamEffect.Process)] bool AllowLaunch = false,
    [property: Flag("--online", help: "Check every installed Workshop mod against Valve's public metadata.",
        Effect = ParamEffect.Network)] bool Online = false);

/// <summary>Reports recorded Workshop items Steam published a newer build of.</summary>
[Payload(typeof(RimWorldModsView))]
[Command("re.product/rimworld.mods.outdated", Summary = "Check RimWorld Workshop mods for updates",
    Execution = CommandExecution.ReadOnly,
    Examples = new[] { "rl rimworld mods outdated" })]
public sealed class RimWorldWorkshopOutdatedCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldWorkshopOutdatedInput>(
        service, "rimworld.mods.outdated");

/// <summary>Input for the Workshop comparison.</summary>
public sealed record RimWorldWorkshopOutdatedInput(
    [property: Flag("--online", help: "Check every installed Workshop mod against Valve's public metadata.",
        Effect = ParamEffect.Network)] bool Online = false);

/// <summary>Measures recorded Workshop content against Steam's own item sizes.</summary>
[Payload(typeof(RimWorldWorkshopIntegrityView))]
[Command("re.product/rimworld.mods.verify", Summary = "Verify RimWorld Workshop content",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Walks every Workshop item Steam recorded for app 294100 and compares its bytes with the "
        + "size in appworkshop_294100.acf. It reports complete, incomplete, extra, missing or "
        + "unknown. This is a size check, not a hash; a same-size change is invisible. It never "
        + "downloads, repairs or deletes Workshop content.",
    Examples = new[] { "rl rimworld mods verify" })]
public sealed class RimWorldWorkshopVerifyCommand(IRimWorldOperations service)
    : ProductCommand<IRimWorldOperations, RimWorldWorkshopVerifyInput>(
        service, "rimworld.mods.verify");

/// <summary>Input for the recorded Workshop integrity check.</summary>
public sealed record RimWorldWorkshopVerifyInput();
