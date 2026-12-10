using Re.Abi;
using Re.Eco.Hytale;
using Re.Vocab.Core;

namespace Re.Module.HytaleOffline;

/// <summary>The same filesystem boundary the official Hytale plugin declares, for the separate
/// test subject kind. The game tree stays borrowed; only launcher-owned user data is owned.</summary>
internal sealed class HytaleOfflineStorage(HytaleGame game) : IStorageBoundaryProvider
{
    public async Task<StorageBoundaryDeclaration> DescribeAsync(
        EntityRef subject,
        CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, HytaleOfflinePlugin.Kind, StringComparison.Ordinal))
            throw new ArgumentException($"'{subject.Kind}' is not a local Hytale instance.");

        var instance = await game.InstanceByIdAsync(subject.Id, ct).ConfigureAwait(false);
        var gameDirectory = Path.GetFullPath(instance.GameDirectory);
        var userData = Path.GetFullPath(instance.UserDataDirectory);
        var roots = new List<WritableRootDeclaration>
        {
            new("fs", gameDirectory, Custody.Borrowed),
        };
        if (!string.Equals(gameDirectory, userData, StringComparison.Ordinal))
        {
            roots.Add(new WritableRootDeclaration(
                "fs",
                userData,
                instance.OwnsUserData ? Custody.Owned : Custody.Borrowed));
        }

        return new StorageBoundaryDeclaration(
            roots,
            [
                Protected(userData, "Saves", "hytale-user-worlds"),
                Protected(userData, "Mods", "hytale-user-mods"),
                Protected(userData, "Logs", "hytale-diagnostic-logs"),
                Protected(userData, "CachedPlayerSkins", "hytale-user-skins"),
                Protected(userData, "CachedAvatarPreviews", "hytale-user-avatars"),
            ]);
    }

    private static SealedSubtreeDeclaration Protected(
        string root,
        string subtree,
        string reason) =>
        new("fs", Path.Combine(root, subtree), reason, Custody.Borrowed);
}
