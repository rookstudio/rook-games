using Re.Eco.Minecraft.Instances;
using ReLib.Meta.Abstractions.Profiles;

namespace Re.Eco.Minecraft.Java;

/// <summary>The production managed Java resolver: it reaches the network exactly where the registry
/// must not. It resolves the instance's merged launch profile to learn the required Java, asks ReLib
/// for a pure, verified runtime description, and translates that into a durable content-addressed
/// generation. The registry then persists the generation as its pending desired state; this resolver
/// itself writes nothing.</summary>
internal sealed class ManagedJavaResolver : IManagedJavaResolver
{
    private readonly MinecraftEngine _engine;
    private readonly MinecraftInstanceRegistry _instances;

    public ManagedJavaResolver(MinecraftEngine engine, MinecraftInstanceRegistry instances)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _instances = instances ?? throw new ArgumentNullException(nameof(instances));
    }

    public async Task<ManagedJavaGeneration> ResolveAsync(
        MinecraftInstance instance,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var resolved = await new MinecraftInstanceResolver(_instances)
            .ResolveAsync(new Re.Abi.EntityRef(MinecraftPlugin.Kind, instance.Id), adoptLegacy: false, ct)
            .ConfigureAwait(false);
        var profile = await _engine.ResolveAsync(resolved.Roots, resolved.Instance.Components, ct).ConfigureAwait(false);
        var requirement = profile.JavaRequirement ?? new JavaRequirement();

        // The runtime tree is content-addressed under the instance's own storage root, so the
        // generation target is stable across replans and confined to what this instance owns.
        using var client = _engine.Create();
        var described = await client.DescribeJavaAsync(profile, ct).ConfigureAwait(false);
        var plan = ManagedJavaPlanner.Translate(instance.StorageRoot, requirement, described);
        return plan.ToGeneration();
    }
}
