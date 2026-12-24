namespace Re.Eco.Minecraft.Mods;

/// <summary>A read-only metadata source used by instance-aware mod discovery.</summary>
internal interface IModSearchProvider
{
    string Provider { get; }

    Task<IReadOnlyList<ModSearchHit>> SearchAsync(
        string query,
        string minecraftVersion,
        string loader,
        CancellationToken ct = default);

    /// <summary>One bounded page of discovery results. The default forwards to the unpaged
    /// contract so a provider that exposes no paging still answers legacy discovery.</summary>
    async Task<IReadOnlyList<ModSearchHit>> SearchAsync(
        string query,
        string minecraftVersion,
        string loader,
        int limit,
        int offset,
        CancellationToken ct = default) =>
        await SearchAsync(query, minecraftVersion, loader, ct).ConfigureAwait(false);
}
