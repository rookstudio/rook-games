using Re.Abi;
using Re.Vocab.Core;

namespace Re.Eco.Drg;

/// <summary>Declares the two trees DRG writes: launcher-owned profile state and the game's
/// <c>FSD/Content/Paks</c> directory for the single integration pak. Steam owns everything else in
/// the install; the main pak, binaries and <c>FSD/Saved</c> are sealed.</summary>
public sealed class DrgStorageBoundaryProvider : IStorageBoundaryProvider
{
    private readonly DrgLayout _layout;

    /// <summary>Creates the provider over one layout.</summary>
    public DrgStorageBoundaryProvider(DrgLayout layout) =>
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));

    /// <inheritdoc />
    public Task<StorageBoundaryDeclaration> DescribeAsync(
        EntityRef subject,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!string.Equals(subject.Kind, DrgPlugin.Kind, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"'{subject.Kind}' is not a Deep Rock Galactic profile subject.", nameof(subject));
        }
        var roots = new List<WritableRootDeclaration>
        {
            new("fs", Path.GetFullPath(_layout.LauncherRoot), Custody.Owned),
        };
        var sealedSubtrees = new List<SealedSubtreeDeclaration>();
        if (_layout.GameRoot is { Length: > 0 } gameRoot)
        {
            var root = Path.GetFullPath(gameRoot);
            roots.Add(new WritableRootDeclaration(
                "fs", Path.Combine(root, "Content", "Paks"), Custody.Owned));
            sealedSubtrees.Add(new SealedSubtreeDeclaration(
                "fs", Path.Combine(root, "Saved"), "drg-user-saves", Custody.Foreign));
            sealedSubtrees.Add(new SealedSubtreeDeclaration(
                "fs",
                Path.Combine(root, "Content", "Paks", Path.GetFileName(DrgSteam.MainPak)),
                "drg-game-pak",
                Custody.Foreign));
            sealedSubtrees.Add(new SealedSubtreeDeclaration(
                "fs", Path.Combine(root, "Binaries"), "drg-game-binaries", Custody.Foreign));
        }
        return Task.FromResult(new StorageBoundaryDeclaration(roots, sealedSubtrees));
    }
}
