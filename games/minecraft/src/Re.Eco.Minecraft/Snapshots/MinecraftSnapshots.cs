using Re.Abi;
using Re.Eco.Minecraft.Instances;
using Re.Vocab.Core;

namespace Re.Eco.Minecraft.Snapshots;

/// <summary>Describes what a Minecraft snapshot covers without taking one. The capture scope is
/// exactly the instance's declared user-data seals, so a backup plugin written against the verb
/// sees the same subtrees the product snapshot path reads, and the exclusions are named with the
/// reasons a person should read before trusting a restore point.</summary>
internal sealed class MinecraftSnapshots(MinecraftStorageBoundaryProvider boundaries) : ISnapshotable
{
    /// <inheritdoc />
    public async Task<SnapshotPlan> DescribeAsync(EntityRef subject, CancellationToken ct)
    {
        var boundary = await boundaries.DescribeAsync(subject, ct).ConfigureAwait(false);
        var targets = boundary.SealedSubtrees
            .Where(subtree => string.Equals(subtree.Kind, "fs", StringComparison.Ordinal))
            .Select(subtree => subtree.Prefix)
            .ToArray();
        var root = boundary.WritableRoots
            .Single(writable => string.Equals(writable.Kind, "fs", StringComparison.Ordinal))
            .Target;

        // The snapshot copy is owned by the platform and byte-exact: its bytes are admitted into
        // the content store under their digest and a restore materializes those exact bytes. The
        // live user data stays borrowed; this promise is about the restore point, not about free
        // mutation of the files it was taken from.
        return new SnapshotPlan(
            targets,
            new Promises(Custody.Owned, Verification.ByteExact),
            Excluded(root));
    }

    private static (string Target, string Reason)[] Excluded(string root) =>
    [
        ($"{root}/mods",
            "publisher-managed content: repair restores it from the desired generation"),
        ($"{root}/shaderpacks", "not part of the instance's declared user-data seals"),
        ($"{root}/logs", "diagnostic output, never personal state"),
        ($"{root}/crash-reports", "diagnostic output, never personal state"),
    ];
}
