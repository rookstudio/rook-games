using Re.Abi;
using Re.Eco.Minecraft.Instances;

namespace Re.Eco.Minecraft.Java;

/// <summary>Durable per-instance managed Java desired-state workflow. Preparation reaches the network
/// through the resolver to describe and translate a runtime into a durable generation; activation is
/// a pure store promotion that mirrors the mod desired-state pattern: pending is written before any
/// effect, and active is replaced only after a successful apply confirms the exact generation.</summary>
internal sealed class MinecraftManagedJavaRegistry
{
    private readonly IStore _store;
    private readonly MinecraftInstanceRegistry _instances;
    private readonly IManagedJavaResolver _resolver;

    public MinecraftManagedJavaRegistry(
        IStore store,
        MinecraftInstanceRegistry instances,
        IManagedJavaResolver resolver)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _instances = instances ?? throw new ArgumentNullException(nameof(instances));
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
    }

    public async Task<MinecraftManagedJavaState> GetAsync(
        string instanceId,
        CancellationToken ct = default)
    {
        _ = await InstanceAsync(instanceId, ct).ConfigureAwait(false);
        return await _store.GetAsync<MinecraftManagedJavaState>(Entity(instanceId), ct)
            .ConfigureAwait(false) ?? new MinecraftManagedJavaState();
    }

    /// <summary>Resolves a durable generation over the network and records it as the pending
    /// revision, leaving any active generation in place until a successful apply confirms this one.
    /// A failure or cancellation before the write leaves persisted state untouched.</summary>
    public async Task<PendingManagedJavaRevision> PrepareAsync(
        string instanceId,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var instance = await InstanceAsync(instanceId, ct).ConfigureAwait(false);
        var current = await _store.GetAsync<MinecraftManagedJavaState>(Entity(instance.Id), ct)
            .ConfigureAwait(false) ?? new MinecraftManagedJavaState();
        var generation = await _resolver.ResolveAsync(instance, ct).ConfigureAwait(false);
        var pending = current with
        {
            Revision = current.Revision + 1,
            Pending = generation,
        };
        await _store.SetAsync(Entity(instance.Id), pending, ct).ConfigureAwait(false);
        return new PendingManagedJavaRevision(pending, generation);
    }

    /// <summary>Promotes the pending generation to active once an apply has materialized exactly it.
    /// The revision and generation id must match the current pending revision, so a stale or replaced
    /// confirmation activates nothing.</summary>
    public async Task<MinecraftManagedJavaState> ConfirmAppliedAsync(
        string instanceId,
        long revision,
        string generation,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(generation);
        var current = await GetAsync(instanceId, ct).ConfigureAwait(false);
        var pending = current.Pending;
        if (pending is null || current.Revision != revision
            || !string.Equals(pending.Generation, generation, StringComparison.Ordinal))
        {
            throw new ManagedJavaActivationException(
                $"Pending managed Java revision {revision} with generation '{generation}' "
                + "was not found.");
        }

        var activated = current with { Active = pending, Pending = null };
        await _store.SetAsync(Entity(instanceId), activated, ct).ConfigureAwait(false);
        return activated;
    }

    private async Task<MinecraftInstance> InstanceAsync(string instanceId, CancellationToken ct) =>
        await _instances.GetAsync(instanceId, ct).ConfigureAwait(false)
        ?? throw new MinecraftInstanceNotFoundException(instanceId);

    private static EntityRef Entity(string instanceId) =>
        new(MinecraftManagedJavaState.ComponentId, instanceId);
}
