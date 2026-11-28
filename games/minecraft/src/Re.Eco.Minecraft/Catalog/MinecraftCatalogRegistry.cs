using Re.Abi;

namespace Re.Eco.Minecraft.Catalog;

/// <summary>Reads and writes the one governed <see cref="MinecraftCatalogSnapshot"/> over the active
/// store. A refresh replaces it; a listing reads it. There is exactly one record, so this is a
/// get/set pair, not a collection.</summary>
internal sealed class MinecraftCatalogRegistry(IStore store)
{
    private readonly IStore _store = store ?? throw new ArgumentNullException(nameof(store));

    private static readonly EntityRef Entity =
        new(MinecraftCatalogSnapshot.ComponentId, MinecraftCatalogSnapshot.CurrentId);

    /// <summary>The governed catalog the last refresh stored, or null if none has run.</summary>
    public Task<MinecraftCatalogSnapshot?> GetAsync(CancellationToken ct = default) =>
        _store.GetAsync<MinecraftCatalogSnapshot>(Entity, ct);

    /// <summary>Replaces the governed catalog with the index a refresh just resolved.</summary>
    public Task SaveAsync(
        IReadOnlyList<CatalogComponent> components,
        string refreshedUtc,
        CancellationToken ct = default) =>
        _store.SetAsync(
            Entity,
            new MinecraftCatalogSnapshot
            {
                Id = MinecraftCatalogSnapshot.CurrentId,
                RefreshedUtc = refreshedUtc,
                Components = components,
            },
            ct);
}
