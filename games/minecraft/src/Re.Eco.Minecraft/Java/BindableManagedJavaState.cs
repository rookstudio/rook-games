using Re.Abi;

namespace Re.Eco.Minecraft.Java;

/// <summary>Binds the host store at activation and reads durable managed Java state, so planning can
/// resolve the desired generation offline — no network, no resolver, exactly as a pure plan
/// requires. Preparation writes this state at selection time; planning only reads it.</summary>
internal sealed class BindableManagedJavaState
{
    private IStore? _store;

    public void Bind(IStore store) =>
        _store = store ?? throw new ArgumentNullException(nameof(store));

    public async Task<MinecraftManagedJavaState> GetAsync(
        string instanceId,
        CancellationToken ct = default)
    {
        var store = _store ?? throw new InvalidOperationException(
            "The managed Java state reader is not active.");
        return await store.GetAsync<MinecraftManagedJavaState>(
                new EntityRef(MinecraftManagedJavaState.ComponentId, instanceId), ct)
            .ConfigureAwait(false)
            ?? new MinecraftManagedJavaState();
    }
}
