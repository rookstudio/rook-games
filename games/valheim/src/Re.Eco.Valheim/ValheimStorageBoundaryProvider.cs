using Re.Abi;
using Re.Vocab.Core;

namespace Re.Eco.Valheim;

/// <summary>Describes the storage a Valheim profile owns: the launcher data root that holds every
/// profile and the loader record, the game directory the launcher links content into, and IronGate's
/// per-user data. The user's worlds and characters stay sealed inside the last one.</summary>
public sealed class ValheimStorageBoundaryProvider : IStorageBoundaryProvider
{
    private static readonly (string Name, string Reason)[] SealedUserContent =
    [
        ("worlds", "valheim-user-worlds"),
        ("worlds_local", "valheim-user-worlds"),
        ("characters", "valheim-user-characters"),
        ("characters_local", "valheim-user-characters"),
    ];

    private readonly ValheimLayout _layout;

    /// <summary>Creates the provider over one layout.</summary>
    public ValheimStorageBoundaryProvider(ValheimLayout layout) =>
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));

    /// <inheritdoc />
    public Task<StorageBoundaryDeclaration> DescribeAsync(
        EntityRef subject,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!string.Equals(subject.Kind, ValheimPlugin.Kind, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"'{subject.Kind}' is not a Valheim profile subject.", nameof(subject));
        }

        var roots = new List<WritableRootDeclaration>
        {
            new("fs", Full(_layout.LauncherRoot), Custody.Owned),
        };
        if (_layout.GameDirectory is { Length: > 0 } game)
            roots.Add(new WritableRootDeclaration("fs", Full(game), Custody.Owned));

        var dataRoot = Full(_layout.GameDataRoot);
        if (!roots.Any(root => string.Equals(root.Target, dataRoot, StringComparison.Ordinal)))
        {
            // The game writes its own saves here; the launcher only needs the root declared so a
            // launch may reach it, and never rewrites the sealed subtrees below.
            roots.Add(new WritableRootDeclaration("fs", dataRoot, Custody.Borrowed));
        }

        return Task.FromResult(new StorageBoundaryDeclaration(
            roots,
            SealedUserContent
                .Select(subtree => new SealedSubtreeDeclaration(
                    "fs",
                    $"{dataRoot}/{subtree.Name}",
                    subtree.Reason,
                    Custody.Foreign))
                .ToArray()));
    }

    private static string Full(string path) => Path.GetFullPath(path);
}
