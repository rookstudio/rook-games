using Re.Abi;
using Re.Eco.Minecraft.Instances;
using ReLib.Meta.Abstractions;

namespace Re.Eco.Minecraft.Mods;

/// <summary>Durable per-instance mod desired-state workflow.</summary>
internal sealed class MinecraftModRegistry
{
    private readonly IStore _store;
    private readonly MinecraftInstanceRegistry _instances;
    private readonly ModDesiredStatePlanner _planner;

    public MinecraftModRegistry(
        IStore store,
        MinecraftInstanceRegistry instances,
        IEnumerable<IModMetadataProvider> providers)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _instances = instances ?? throw new ArgumentNullException(nameof(instances));
        _planner = new ModDesiredStatePlanner(providers);
    }

    public async Task<MinecraftModDesiredState> GetAsync(
        string instanceId,
        CancellationToken ct = default)
    {
        _ = await InstanceAsync(instanceId, ct).ConfigureAwait(false);
        return await _store.GetAsync<MinecraftModDesiredState>(Entity(instanceId), ct)
            .ConfigureAwait(false) ?? new MinecraftModDesiredState();
    }

    public async Task<IReadOnlyList<RequestedModRoot>> ListAsync(
        string instanceId,
        CancellationToken ct = default) =>
        (await GetAsync(instanceId, ct).ConfigureAwait(false)).Requested
            .OrderBy(root => root.Provider, StringComparer.Ordinal)
            .ThenBy(root => root.ProjectId, StringComparer.Ordinal)
            .ToArray();

    public Task<PendingModRevision> AddAsync(
        string instanceId,
        string provider,
        string projectId,
        string? pinnedVersion = null,
        CancellationToken ct = default) => ChangeAsync(
            instanceId,
            (state, instance, token) => _planner.AddAsync(
                state, provider, projectId, instance.GameVersion, Loader(instance), pinnedVersion, token),
            ct);

    public Task<PendingModRevision> RemoveAsync(
        string instanceId,
        string provider,
        string projectId,
        CancellationToken ct = default) => ChangeAsync(
            instanceId,
            (state, instance, token) => _planner.RemoveAsync(
                state, provider, projectId, instance.GameVersion, Loader(instance), token),
            ct);

    public Task<PendingModRevision> EnableAsync(
        string instanceId,
        string provider,
        string projectId,
        CancellationToken ct = default) => ChangeAsync(
            instanceId,
            (state, instance, token) => _planner.EnableAsync(
                state, provider, projectId, instance.GameVersion, Loader(instance), token),
            ct);

    public Task<PendingModRevision> DisableAsync(
        string instanceId,
        string provider,
        string projectId,
        CancellationToken ct = default) => ChangeAsync(
            instanceId,
            (state, instance, token) => _planner.DisableAsync(
                state, provider, projectId, instance.GameVersion, Loader(instance), token),
            ct);

    public Task<PendingModRevision> UpdateAsync(
        string instanceId,
        string provider,
        string projectId,
        CancellationToken ct = default) => ChangeAsync(
            instanceId,
            (state, instance, token) => _planner.UpdateAsync(
                state, provider, projectId, instance.GameVersion, Loader(instance), token),
            ct);

    public Task<PendingModRevision> UpdateAllAsync(
        string instanceId,
        CancellationToken ct = default) => ChangeAsync(
            instanceId,
            (state, instance, token) => _planner.UpdateAllAsync(
                state, instance.GameVersion, Loader(instance), token),
            ct);

    /// <summary>Resolves an explicit desired set without writing the pending revision. The content
    /// capability uses this to answer what an install would do while the game's existing command
    /// remains the only mutation path.</summary>
    public async Task<PendingModRevision> PlanAsync(
        string instanceId,
        IReadOnlyList<RequestedModRoot> roots,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(roots);
        var instance = await InstanceAsync(instanceId, ct).ConfigureAwait(false);
        var current = await GetAsync(instance.Id, ct).ConfigureAwait(false);
        var merged = current.Requested
            .ToDictionary(
                root => (root.Provider, root.ProjectId),
                root => root);
        foreach (var root in roots)
            merged[(root.Provider, root.ProjectId)] = root;
        return await _planner.PlanAsync(
                current,
                merged.Values
                    .OrderBy(root => root.Provider, StringComparer.Ordinal)
                    .ThenBy(root => root.ProjectId, StringComparer.Ordinal)
                    .ToArray(),
                instance.GameVersion,
                Loader(instance),
                ct)
            .ConfigureAwait(false);
    }

    public async Task<MinecraftModDesiredState> ConfirmAppliedAsync(
        string instanceId,
        long revision,
        string generation,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(generation);
        var current = await GetAsync(instanceId, ct).ConfigureAwait(false);
        var pending = current.Pending;
        if (pending is null || pending.Revision != revision
            || !string.Equals(pending.Recipe.Generation, generation, StringComparison.Ordinal))
        {
            throw new ModActivationException(
                $"Pending mod revision {revision} with generation '{generation}' was not found.");
        }

        var activated = current with { Active = pending, Pending = null };
        await _store.SetAsync(Entity(instanceId), activated, ct).ConfigureAwait(false);
        return activated;
    }

    private async Task<PendingModRevision> ChangeAsync(
        string instanceId,
        Func<MinecraftModDesiredState, MinecraftInstance, CancellationToken,
            Task<PendingModRevision>> change,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var instance = await InstanceAsync(instanceId, ct).ConfigureAwait(false);
        var current = await _store.GetAsync<MinecraftModDesiredState>(Entity(instance.Id), ct)
            .ConfigureAwait(false) ?? new MinecraftModDesiredState();
        var pending = await change(current, instance, ct).ConfigureAwait(false);
        await _store.SetAsync(Entity(instance.Id), pending.State, ct).ConfigureAwait(false);
        return pending;
    }

    private async Task<MinecraftInstance> InstanceAsync(string instanceId, CancellationToken ct) =>
        await _instances.GetAsync(instanceId, ct).ConfigureAwait(false)
        ?? throw new MinecraftInstanceNotFoundException(instanceId);

    private static string Loader(MinecraftInstance instance) =>
        instance.Loader is null || instance.Loader.Uid == "vanilla"
            ? "vanilla"
            : instance.Loader.Uid switch
            {
                WellKnownUids.Fabric => "fabric",
                WellKnownUids.Quilt => "quilt",
                WellKnownUids.Forge => "forge",
                WellKnownUids.NeoForge => "neoforge",
                WellKnownUids.LiteLoader => "liteloader",
                var uid => uid,
            };

    private static EntityRef Entity(string instanceId) =>
        new(MinecraftModDesiredState.ComponentId, instanceId);
}
