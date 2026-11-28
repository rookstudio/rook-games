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
}
