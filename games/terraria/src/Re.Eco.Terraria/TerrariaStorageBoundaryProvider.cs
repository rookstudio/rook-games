using Re.Abi;
using Re.Vocab.Core;

namespace Re.Eco.Terraria;

/// <summary>Describes the tModLoader data root this launcher writes and the save subtrees tModLoader
/// itself owns. The root is absolute because it is the store's own per-user directory, outside the
/// kernel workspace; a plan routes to it by naming the same opaque absolute target as
/// <see cref="Re.Kernel.Contracts.StepEnvelope.Root"/> and every effect stays relative to it.
/// The sealed subtrees are relative for the same reason: they are matched against those relative
/// targets, and a seal must never accidentally cover a different root's identically named
/// directory.</summary>
internal sealed class TerrariaStorageBoundaryProvider(TerrariaLayout layout) : IStorageBoundaryProvider
{
    public Task<StorageBoundaryDeclaration> DescribeAsync(
        EntityRef subject,
        CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, TerrariaPlugin.Kind, StringComparison.Ordinal))
            throw new ArgumentException("The subject is not a Terraria profile.", nameof(subject));

        return Task.FromResult(new StorageBoundaryDeclaration(
            [new WritableRootDeclaration("fs", layout.DataRoot, Custody.Owned)],
            [
                Protected("Worlds", "terraria-user-worlds"),
                Protected("Players", "terraria-user-players"),
                Protected("tModLoader/Worlds", "terraria-user-worlds"),
                Protected("tModLoader/Players", "terraria-user-players"),
            ]));
    }

    private static SealedSubtreeDeclaration Protected(string subtree, string reason) =>
        new("fs", subtree, reason, Custody.Borrowed);
}
