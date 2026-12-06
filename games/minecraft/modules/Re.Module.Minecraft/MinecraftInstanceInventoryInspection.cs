using Re.Abi;
using Re.Application.Doctor;
using Re.Eco.Minecraft.Instances;

namespace Re.Module.Minecraft;

/// <summary>Projects Minecraft's internal instance health into the doctor's neutral inventory port.
/// Only this module sees both the ecosystem descriptor and the application seam.</summary>
internal sealed class MinecraftInstanceInventoryInspection(Func<IStore> store)
    : IInstanceInventoryInspection
{
    private readonly Func<IStore> _store =
        store ?? throw new ArgumentNullException(nameof(store));

    /// <inheritdoc />
    public async Task<IReadOnlyList<EcosystemInstanceHealth>> ReadAsync(CancellationToken ct)
    {
        var inspector = new MinecraftInstanceHealthInspector(_store());
        var instances = await inspector.ReadAsync(ct).ConfigureAwait(false);
        return instances.Select(instance => new EcosystemInstanceHealth(
            instance.InstanceId,
            instance.LayoutOutdated,
            instance.InstallIncomplete,
            instance.ContentPending,
            instance.ExplicitJavaTargetMissing,
            instance.ManagedJavaRuntimePending,
            instance.ManagedJavaRuntimeUnresolved)).ToArray();
    }
}
