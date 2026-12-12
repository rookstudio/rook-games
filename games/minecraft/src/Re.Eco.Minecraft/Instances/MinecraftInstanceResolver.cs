using Re.Abi;
using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Sourcing;

namespace Re.Eco.Minecraft.Instances;

/// <summary>Resolves named descriptors and the exact metadata roots used by planning and launch.</summary>
internal sealed class MinecraftInstanceResolver(MinecraftInstanceRegistry registry)
{
    public async Task<ResolvedMinecraftInstance> ResolveAsync(
        EntityRef subject,
        bool adoptLegacy = true,
        CancellationToken ct = default)
    {
        if (!string.Equals(subject.Kind, MinecraftPlugin.Kind, StringComparison.Ordinal))
            throw new ArgumentException("The subject is not a Minecraft instance.", nameof(subject));

        var instance = await registry.GetAsync(subject.Id, ct).ConfigureAwait(false);
        if (instance is null && adoptLegacy)
            instance = await registry.AdoptLegacyAsync(subject.Id, ct).ConfigureAwait(false);
        if (instance is null)
            throw new MinecraftInstanceNotFoundException(subject.Id);

        return new ResolvedMinecraftInstance(instance, MinecraftComponents.Roots(instance));
    }
}

internal sealed record ResolvedMinecraftInstance(
    MinecraftInstance Instance,
    IReadOnlyList<MetaComponentRef> Roots);
