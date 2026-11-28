using Re.Abi;
using Re.Eco.Minecraft.Instances;

namespace Re.Module.Minecraft;

/// <summary>Records that an instance's install reached its desired state. The seal is the local
/// durable fact <c>status</c> and the first-run readiness report read; it is written only after the
/// ordinary reconciliation workflow reports full success, never before or on a partial apply.</summary>
internal static class MinecraftInstallSeal
{
    public static async Task StampAsync(IStore store, string instanceId, CancellationToken ct)
    {
        var entity = new EntityRef(MinecraftInstance.ComponentId, instanceId);
        if (await store.GetAsync<MinecraftInstance>(entity, ct).ConfigureAwait(false)
            is not { } instance)
        {
            return;
        }
        if (instance.Install.ActiveSeal is not null && instance.Install.PendingSeal is null)
            return;

        await store.SetAsync(
            entity,
            instance with
            {
                Install = new MinecraftInstallState(
                    instance.Install.ActiveSeal ?? DateTimeOffset.UtcNow.ToString("O"),
                    PendingSeal: null),
            },
            ct).ConfigureAwait(false);
    }
}
