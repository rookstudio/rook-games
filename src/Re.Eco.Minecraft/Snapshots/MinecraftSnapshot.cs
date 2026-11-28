using Re.Abi;

namespace Re.Eco.Minecraft.Snapshots;

/// <summary>A durable record of one captured snapshot of an instance's user-owned storage. The
/// bytes themselves live in the kernel content store, addressed by the digest each entry carries;
/// this component holds only the manifest that maps a file back to its blob, so a snapshot survives
/// a restart and a restore is a pure function of durable state.</summary>
[Component(ComponentId, SchemaVersion)]
internal sealed record MinecraftSnapshot
{
    public const string ComponentId = "eco.minecraft/snapshot";
    public const int SchemaVersion = 1;

    /// <summary>The durable key, <c>{instanceId}:{snapshotId}</c> — unique across instances so one
    /// query lists them all and a filter by prefix lists one instance's own.</summary>
    public required string Id { get; init; }

    /// <summary>The instance this snapshot was taken of.</summary>
    public required string InstanceId { get; init; }

    /// <summary>The short, human-facing id, unique within the instance.</summary>
    public required string SnapshotId { get; init; }

    /// <summary>An optional label a person gave the snapshot.</summary>
    public string? Label { get; init; }

    /// <summary>When the capture completed, ISO-8601 UTC, so listings sort newest-first without a
    /// machine clock reaching the durable record.</summary>
    public required string CreatedUtc { get; init; }

    /// <summary>The instance's game version at capture time, shown in a listing.</summary>
    public required string GameVersion { get; init; }

    /// <summary>Every captured file, addressed by its content-store blob. Sorted by target so the
    /// manifest is a deterministic function of what was on disk.</summary>
    public required IReadOnlyList<MinecraftSnapshotEntry> Entries { get; init; }

    /// <summary>True when the platform took this snapshot itself before a restore, so a restore is
    /// reversible. Distinguished from a person's own snapshot in a listing.</summary>
    public bool Automatic { get; init; }
}

/// <summary>One file in a snapshot manifest.</summary>
/// <param name="Target">The realm-relative target, e.g. <c>eco.minecraft/instance/main/saves/world/level.dat</c>.</param>
/// <param name="Blob">The content-store address, <c>algorithm:hex</c>, that holds the file's bytes.</param>
/// <param name="Size">The file's exact byte length at capture, shown in a listing and checked on restore.</param>
internal sealed record MinecraftSnapshotEntry(string Target, string Blob, long Size);
