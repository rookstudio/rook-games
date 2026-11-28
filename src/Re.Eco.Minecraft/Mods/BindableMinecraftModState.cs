using Re.Abi;

namespace Re.Eco.Minecraft.Mods;

/// <summary>Binds the host store at activation and reads durable mod desired-state, so planning can
/// resolve the desired mod generation offline — no network, no provider, exactly as a pure plan
/// requires. A mod change writes this state at request time; planning only reads it.</summary>
internal sealed class BindableMinecraftModState
{
    private IStore? _store;

    public void Bind(IStore store) =>
        _store = store ?? throw new ArgumentNullException(nameof(store));

    public async Task<MinecraftModDesiredState> GetAsync(
        string instanceId,
        CancellationToken ct = default)
    {
        var store = _store ?? throw new InvalidOperationException(
            "The mod desired-state reader is not active.");
        return await store.GetAsync<MinecraftModDesiredState>(
                new EntityRef(MinecraftModDesiredState.ComponentId, instanceId), ct)
            .ConfigureAwait(false)
            ?? new MinecraftModDesiredState();
    }
}
