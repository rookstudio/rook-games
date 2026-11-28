using Re.Abi;

namespace Re.Eco.Minecraft.Instances;

/// <summary>Binds the host store at activation while keeping configured services stable.</summary>
internal sealed class BindableMinecraftInstanceResolver
{
    private MinecraftInstanceResolver? _resolver;

    public void Bind(IStore store) =>
        _resolver = new MinecraftInstanceResolver(new MinecraftInstanceRegistry(
            store ?? throw new ArgumentNullException(nameof(store))));

    public Task<ResolvedMinecraftInstance> ResolveAsync(
        EntityRef subject,
        bool adoptLegacy = true,
        CancellationToken ct = default) =>
        (_resolver ?? throw new InvalidOperationException(
            "The Minecraft instance resolver is not active."))
        .ResolveAsync(subject, adoptLegacy, ct);
}
