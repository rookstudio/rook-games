using Re.Abi;
using Re.Vocab.Core;

namespace Re.Eco.Sunrise;

/// <summary>Describes a byte-exact snapshot of the Sunrise user-data subtrees. Capture and restore
/// stay in the generic kernel snapshot path; this ecosystem only names the scope and exclusions.</summary>
internal sealed class SunriseSnapshots(SunriseStorage storage) : ISnapshotable
{
    public async Task<SnapshotPlan> DescribeAsync(EntityRef subject, CancellationToken ct)
    {
        var boundary = await storage.DescribeAsync(subject, ct).ConfigureAwait(false);
        var targets = boundary.SealedSubtrees
            .Where(subtree => string.Equals(subtree.Kind, "fs", StringComparison.Ordinal))
            .Select(subtree => subtree.Prefix)
            .ToArray();
        var root = boundary.WritableRoots
            .Single(writable => string.Equals(writable.Kind, "fs", StringComparison.Ordinal))
            .Target;
        return new SnapshotPlan(
            targets,
            new Promises(Custody.Owned, Verification.ByteExact),
            [
                ($"{root}/logs", "diagnostic output, never personal state"),
                ($"{root}/crash-reports", "diagnostic output, never personal state"),
                ($"{root}/resourcepacks", "publisher-managed content"),
            ]);
    }
}
