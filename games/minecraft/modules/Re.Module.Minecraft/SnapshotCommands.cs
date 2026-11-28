using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Cli.Commands.Product;

/// <summary>Captures an instance's user-owned storage into a restorable snapshot.</summary>
[Command("re.product/minecraft.snapshot.create", Summary = "Snapshot an instance's saves and config",
    Examples = new[] { "rl minecraft snapshot create MyPack --label pre-update" })]
public sealed class SnapshotCreateCommand(ISnapshotOperations service)
    : ProductCommand<ISnapshotOperations, SnapshotCreateInput>(service, "snapshot.create");

/// <summary>Input for creating a snapshot.</summary>
public sealed record SnapshotCreateInput(
    [property: Argument("instance", required: false, help:
        "The instance to snapshot (name or id); defaults to the selected instance."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null,
    [property: Option("--label", help: "A short label to remember the snapshot by.")]
    string? Label = null);

/// <summary>Lists an instance's snapshots, newest first.</summary>
[Command("re.product/minecraft.snapshot.list", Summary = "List an instance's snapshots",
    Examples = new[] { "rl minecraft snapshot list MyPack" })]
public sealed class SnapshotListCommand(ISnapshotOperations service)
    : ProductCommand<ISnapshotOperations, SnapshotListInput>(service, "snapshot.list");

/// <summary>Input for listing snapshots.</summary>
public sealed record SnapshotListInput(
    [property: Argument("instance", required: false, help:
        "The instance whose snapshots to list (name or id); defaults to the selected instance."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

/// <summary>Restores an instance's user-owned storage from a snapshot.</summary>
[Command("re.product/minecraft.snapshot.restore", Summary = "Restore an instance from a snapshot",
    Description =
        "Restore an instance from a snapshot. This overwrites the instance's current saves and config and refuses to run without --yes.",
    Examples = new[] { "rl minecraft snapshot restore <snapshot-id> MyPack --yes" })]
public sealed class SnapshotRestoreCommand(ISnapshotOperations service)
    : ProductCommand<ISnapshotOperations, SnapshotRestoreInput>(service, "snapshot.restore");

/// <summary>Input for restoring a snapshot. The snapshot id is the short id a listing shows;
/// restore writes over existing files and is gated by <c>--yes</c>.</summary>
public sealed record SnapshotRestoreInput(
    [property: Argument("snapshot", help: "The snapshot id to restore, as a listing shows it.")]
    string Snapshot,
    [property: Argument("instance", required: false, help:
        "The instance to restore into (name or id); defaults to the selected instance."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null,
    [property: Flag("--yes", help:
        "Confirm the restore; it overwrites existing files and refuses to run without it.",
        Effect = ParamEffect.Write)]
    bool Confirmed = false);

/// <summary>Deletes one snapshot's manifest.</summary>
[Command("re.product/minecraft.snapshot.delete", Summary = "Delete a snapshot",
    Description =
        "Permanently delete a snapshot. Refuses to run without --yes.",
    Examples = new[] { "rl minecraft snapshot delete <snapshot-id> MyPack --yes" })]
public sealed class SnapshotDeleteCommand(ISnapshotOperations service)
    : ProductCommand<ISnapshotOperations, SnapshotDeleteInput>(service, "snapshot.delete");

/// <summary>Input for deleting a snapshot. Deleting a snapshot forgets a restore point, so it is
/// gated by <c>--yes</c>; the captured bytes remain in the content store until 'rl minecraft store collect'
/// reclaims those no snapshot or instance still names.</summary>
public sealed record SnapshotDeleteInput(
    [property: Argument("snapshot", help: "The snapshot id to delete, as a listing shows it.")]
    string Snapshot,
    [property: Argument("instance", required: false, help:
        "The instance the snapshot belongs to (name or id); defaults to the selected instance."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null,
    [property: Flag("--yes", help:
        "Confirm the deletion; it forgets a restore point and refuses to run without it.",
        Effect = ParamEffect.Delete)]
    bool Confirmed = false);

/// <summary>Adds snapshot commands to a plugin.</summary>
public static class SnapshotCommandRegistration
{
    /// <summary>Registers the snapshot command group.</summary>
    public static void AddSnapshotCommands(this IPluginBuilder builder)
    {
        builder.AddCommand<SnapshotCreateCommand, SnapshotCreateInput, ProductCommandResult>();
        builder.AddCommand<SnapshotListCommand, SnapshotListInput, ProductCommandResult>();
        builder.AddCommand<SnapshotRestoreCommand, SnapshotRestoreInput, ProductCommandResult>();
        builder.AddCommand<SnapshotDeleteCommand, SnapshotDeleteInput, ProductCommandResult>();
    }
}
