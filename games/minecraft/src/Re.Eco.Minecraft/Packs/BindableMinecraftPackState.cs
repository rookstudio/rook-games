using Re.Abi;

namespace Re.Eco.Minecraft.Packs;

/// <summary>Binds the host store at activation and reads durable pack desired-state, so planning can
/// resolve the desired pack generation offline — no archive, no network, exactly as a pure plan
/// requires. A pack import writes this state; planning only reads it.</summary>
internal sealed class BindableMinecraftPackState
{
    private IStore? _store;

    public void Bind(IStore store) =>
        _store = store ?? throw new ArgumentNullException(nameof(store));

    public async Task<MinecraftPackDesiredState?> GetAsync(
        string instanceId,
        CancellationToken ct = default)
    {
        var store = _store ?? throw new InvalidOperationException(
            "The pack desired-state reader is not active.");
        return await store.GetAsync<MinecraftPackDesiredState>(
                new EntityRef(MinecraftPackDesiredState.ComponentId, instanceId), ct)
            .ConfigureAwait(false);
    }
}
