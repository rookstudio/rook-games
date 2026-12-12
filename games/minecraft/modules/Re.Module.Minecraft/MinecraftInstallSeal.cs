using Re.Abi;
using Re.Eco.Minecraft.Instances;

namespace Re.Module.Minecraft;

/// <summary>Records that an instance's install reached its desired state. The seal is the local
/// durable fact <c>status</c> and the first-run readiness report read; it is written only after the
/// ordinary reconciliation workflow reports full success, never before or on a partial apply.</summary>
internal static class MinecraftInstallSeal
{
    /// <summary>Records that an install or repair is in progress. The active seal, if any, stays
    /// active: the old generation is still what a launch trusts until the new apply commits. The
    /// pending seal is what readiness and the doctor read as an interrupted install.</summary>
    public static async Task BeginAsync(IStore store, string instanceId, CancellationToken ct)
    {
        var entity = new EntityRef(MinecraftInstance.ComponentId, instanceId);
        if (await store.GetAsync<MinecraftInstance>(entity, ct).ConfigureAwait(false)
            is not { } instance)
        {
            return;
        }
        if (instance.Install.PendingSeal is not null)
            return;

        await store.SetAsync(
            entity,
            instance with
            {
                Install = instance.Install with
                {
                    PendingSeal = DateTimeOffset.UtcNow.ToString("O"),
                },
            },
            ct).ConfigureAwait(false);
    }

    public static async Task StampAsync(IStore store, string instanceId, CancellationToken ct)
    {
        var entity = new EntityRef(MinecraftInstance.ComponentId, instanceId);
        if (await store.GetAsync<MinecraftInstance>(entity, ct).ConfigureAwait(false)
            is not { } instance)
        {
            return;
        }

        await store.SetAsync(
            entity,
            instance with
            {
                Install = new MinecraftInstallState(
                    DateTimeOffset.UtcNow.ToString("O"),
                    PendingSeal: null,
                    instance.DesiredModRevision),
            },
            ct).ConfigureAwait(false);
    }
}
