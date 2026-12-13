using Re.Abi;
using Re.Vocab.Core;

namespace Re.Eco.Minecraft.Instances;

/// <summary>Describes the storage owned by one named Minecraft instance without exposing physical paths.</summary>
internal sealed class MinecraftStorageBoundaryProvider : IStorageBoundaryProvider
{
    private IStore? _store;

    public MinecraftStorageBoundaryProvider()
    {
    }

    public MinecraftStorageBoundaryProvider(IStore store) => Bind(store);

    public void Bind(IStore store) =>
        _store = store ?? throw new ArgumentNullException(nameof(store));

    public async Task<StorageBoundaryDeclaration> DescribeAsync(
        EntityRef subject,
        CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, MinecraftPlugin.Kind, StringComparison.Ordinal))
            throw new ArgumentException("The subject is not a Minecraft instance.", nameof(subject));

        var store = _store
            ?? throw new InvalidOperationException("The Minecraft storage provider is not active.");
        var instance = await store.GetAsync<MinecraftInstance>(subject, ct).ConfigureAwait(false)
            ?? throw new MinecraftInstanceNotFoundException(subject.Id);
        var root = instance.StorageRoot;

        return new StorageBoundaryDeclaration(
            [new WritableRootDeclaration("fs", root, Custody.Owned)],
            [
                Protected(root, "saves", "minecraft-user-saves"),
                Protected(root, "config", "minecraft-user-config"),
                Protected(root, "screenshots", "minecraft-user-screenshots"),
                Protected(root, "resourcepacks", "minecraft-user-resourcepacks"),
                Protected(root, "shaderpacks", "minecraft-user-shaderpacks"),
            ]);
    }

    private static SealedSubtreeDeclaration Protected(
        string root,
        string subtree,
        string reason) =>
        new("fs", $"{root}/{subtree}", reason, Custody.Borrowed);
}
