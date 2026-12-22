using Re.Abi;
using Re.Contracts.Commands;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Worlds;
using Re.GameKit;

namespace Re.Module.Minecraft;

/// <summary>The worlds a Minecraft instance owns, with the Prism-style actions a surface needs:
/// list, inspect, export, import, back up and delete. Backups land under the launcher's data
/// directory by default so they survive an instance repair, and every path is confined to the
/// instance's own saves directory.</summary>
internal interface IWorldOperations : IProductOperations;

/// <summary>Lists the worlds under an instance's saves directory.</summary>
[Payload(typeof(MinecraftWorldList))]
[Command("re.product/minecraft.world.list", Summary = "List Minecraft worlds",
    Examples = new[] { "rl minecraft world list", "rl minecraft world list --instance MyPack" })]
internal sealed class WorldListCommand(IWorldOperations service)
    : ProductCommand<IWorldOperations, WorldListInput>(service, "world.list");

/// <summary>Input for world listing.</summary>
public sealed record WorldListInput(
    [property: Option("--instance", help:
        "Instance whose worlds to list (name or id); defaults to the selected instance."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

/// <summary>Shows one world's level metadata and size.</summary>
[Payload(typeof(MinecraftWorldView))]
[Command("re.product/minecraft.world.show", Summary = "Show a Minecraft world",
    Examples = new[] { "rl minecraft world show MyWorld" })]
internal sealed class WorldShowCommand(IWorldOperations service)
    : ProductCommand<IWorldOperations, WorldShowInput>(service, "world.show");

/// <summary>Input for showing one world.</summary>
public sealed record WorldShowInput(
    [property: Argument("world", help: "The world directory name (Tab-completes)."),
        Completer(typeof(WorldCompleter))]
    string World,
    [property: Option("--instance", help: "Instance that owns the world; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

/// <summary>Exports one world as a portable zip.</summary>
[Payload(typeof(MinecraftWorldArchiveView))]
[Command("re.product/minecraft.world.export", Summary = "Export a Minecraft world",
    Description =
        "Write a world as a zip rooted at its directory name. Refuses to overwrite an existing file.",
    Examples = new[] { "rl minecraft world export MyWorld MyWorld.zip" })]
internal sealed class WorldExportCommand(IWorldOperations service)
    : ProductCommand<IWorldOperations, WorldExportInput>(service, "world.export");

/// <summary>Input for exporting a world.</summary>
public sealed record WorldExportInput(
    [property: Argument("world", help: "The world directory name (Tab-completes)."),
        Completer(typeof(WorldCompleter))]
    string World,
    [property: Argument("file", help: "Path to write the world zip to.", Control = ParamControl.File,
        Effect = ParamEffect.Write)]
    string File,
    [property: Option("--instance", help: "Instance that owns the world; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

/// <summary>Writes a timestamped backup of one world.</summary>
[Payload(typeof(MinecraftWorldArchiveView))]
[Command("re.product/minecraft.world.backup", Summary = "Back up a Minecraft world",
    Examples = new[] { "rl minecraft world backup MyWorld", "rl minecraft world backup MyWorld --out backups/MyWorld.zip" })]
internal sealed class WorldBackupCommand(IWorldOperations service)
    : ProductCommand<IWorldOperations, WorldBackupInput>(service, "world.backup");

/// <summary>Input for backing up a world.</summary>
public sealed record WorldBackupInput(
    [property: Argument("world", help: "The world directory name (Tab-completes)."),
        Completer(typeof(WorldCompleter))]
    string World,
    [property: Option("--out", help:
        "Backup file path; defaults to the launcher's data directory with a timestamp.",
        Control = ParamControl.File, Effect = ParamEffect.Write)]
    string? Out = null,
    [property: Option("--keep", help:
        "Number of launcher-managed backups to keep per world (default 10). Only files this "
        + "command names with its timestamp pattern are pruned.")]
    int? Keep = null,
    [property: Option("--instance", help: "Instance that owns the world; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

/// <summary>Lists backups the launcher wrote for an instance.</summary>
[Payload(typeof(MinecraftWorldBackupList))]
[Command("re.product/minecraft.world.backups", Summary = "List world backups",
    Examples = new[] { "rl minecraft world backups" })]
internal sealed class WorldBackupsCommand(IWorldOperations service)
    : ProductCommand<IWorldOperations, WorldBackupsInput>(service, "world.backups");

/// <summary>Input for listing world backups.</summary>
public sealed record WorldBackupsInput(
    [property: Option("--instance", help: "Instance whose backups to list; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

/// <summary>Imports a world zip into an instance.</summary>
[Payload(typeof(MinecraftWorldImportView))]
[Command("re.product/minecraft.world.import", Summary = "Import a Minecraft world",
    Execution = CommandExecution.LongRunning,
    Description =
        "Import a world archive. The archive may carry the world files at its root or one top-level "
        + "world directory. A world with the same directory name is never overwritten.",
    Examples = new[] { "rl minecraft world import MyWorld.zip", "rl minecraft world import MyWorld.zip --name NewName" })]
internal sealed class WorldImportCommand(IWorldOperations service)
    : ProductCommand<IWorldOperations, WorldImportInput>(service, "world.import");

/// <summary>Input for importing a world.</summary>
public sealed record WorldImportInput(
    [property: Argument("file", help: "Path to the world zip.", Control = ParamControl.File)]
    string File,
    [property: Option("--name", help:
        "Directory name for the imported world; defaults to the level name or the archive name.")]
    string? Name = null,
    [property: Option("--instance", help: "Instance to import into; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

/// <summary>Restores a world from one of the launcher's own backups.</summary>
[Payload(typeof(MinecraftWorldImportView))]
[Command("re.product/minecraft.world.restore", Summary = "Restore a world backup",
    Execution = CommandExecution.LongRunning,
    Description =
        "Import a backup written by 'world backup' through the same confined extraction an "
        + "ordinary world import uses. An existing world with the same name is never overwritten.",
    Examples = new[]
    {
        "rl minecraft world restore MyWorld-20240101-120000.zip",
        "rl minecraft world restore MyWorld-20240101-120000.zip --name MyWorld",
    })]
internal sealed class WorldRestoreCommand(IWorldOperations service)
    : ProductCommand<IWorldOperations, WorldRestoreInput>(service, "world.restore");

/// <summary>Input for restoring a launcher-managed world backup.</summary>
public sealed record WorldRestoreInput(
    [property: Argument("backup", help:
        "Backup file name as shown by 'world backup(s)'; it is resolved inside the instance's own "
        + "backup directory.")]
    string Backup,
    [property: Option("--name", help:
        "Directory name for the restored world; defaults to the level name or the backup name.")]
    string? Name = null,
    [property: Option("--instance", help: "Instance that owns the backup; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

/// <summary>Deletes one world directory.</summary>
[Payload(typeof(MinecraftWorldDeleteView))]
[Command("re.product/minecraft.world.delete", Summary = "Delete a Minecraft world",
    Description = "Permanently delete a world. Refuses to run without --yes.",
    Examples = new[] { "rl minecraft world delete MyWorld --yes" })]
internal sealed class WorldDeleteCommand(IWorldOperations service)
    : ProductCommand<IWorldOperations, WorldDeleteInput>(service, "world.delete");

/// <summary>Input for deleting a world.</summary>
public sealed record WorldDeleteInput(
    [property: Argument("world", help: "The world directory name (Tab-completes)."),
        Completer(typeof(WorldCompleter))]
    string World,
    [property: Option("--instance", help: "Instance that owns the world; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null,
    [property: Flag("--yes", help: "Confirm the deletion; the command refuses without it.",
        Effect = ParamEffect.Delete)]
    bool Confirmed = false);
