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

    /// <summary>Toggles several requested roots in one revision, refusing the whole batch before a
    /// write when any root is unknown or a disabled root remains required by an enabled mod.</summary>
    public Task<PendingModRevision> SetEnabledAsync(
        string instanceId,
        IReadOnlyList<(string Provider, string ProjectId)> mods,
        bool enabled,
        CancellationToken ct = default) => ChangeAsync(
            instanceId,
            (state, instance, token) => _planner.SetEnabledAsync(
                state, mods, enabled, instance.GameVersion, Loader(instance), token),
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

    /// <summary>Resolves the incoming roots against the instance's existing roots without writing
    /// the pending revision. Existing unrelated roots keep their disabled state and pins, a
    /// repeated selection is idempotent, and every enabled root resolves in one shared closure.</summary>
    public async Task<PendingModRevision> PlanAsync(
        string instanceId,
        IReadOnlyList<RequestedModRoot> roots,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(roots);
        var instance = await InstanceAsync(instanceId, ct).ConfigureAwait(false);
        var current = await GetAsync(instance.Id, ct).ConfigureAwait(false);
        return await ResolveMergedAsync(current, roots, instance, ct).ConfigureAwait(false);
    }

    /// <summary>The platform catalog's additive install path: merges the selections into the
    /// instance's existing requested roots, resolves the whole desired set once, and writes one
    /// pending revision. Unlike <see cref="AddAsync"/> — the single-root CLI add that refuses a
    /// duplicate — a selection that is already requested is idempotent, and a refusal leaves the
    /// durable state untouched because nothing is written until the full closure resolves.</summary>
    public async Task<PendingModRevision> MergeAsync(
        string instanceId,
        IReadOnlyList<RequestedModRoot> roots,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(roots);
        return await ChangeAsync(
                instanceId,
                (state, instance, token) => ResolveMergedAsync(state, roots, instance, token),
                ct)
            .ConfigureAwait(false);
    }

    private Task<PendingModRevision> ResolveMergedAsync(
        MinecraftModDesiredState current,
        IReadOnlyList<RequestedModRoot> roots,
        MinecraftInstance instance,
        CancellationToken ct) =>
        _planner.PlanAsync(
            current,
            MergeRoots(current.Requested, roots),
            instance.GameVersion,
            Loader(instance),
            ct);

    /// <summary>Adds the incoming roots to the existing requested set by provider:project key.
    /// Existing unrelated roots are carried over unchanged; a selected existing root keeps its pin
    /// unless the selection names a new one, and the selection's enabled flag applies to it.</summary>
    internal static RequestedModRoot[] MergeRoots(
        IReadOnlyList<RequestedModRoot> existing,
        IReadOnlyList<RequestedModRoot> incoming)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(incoming);
        var merged = new Dictionary<(string Provider, string ProjectId), RequestedModRoot>();
        foreach (var root in existing)
            merged[(root.Provider, root.ProjectId)] = root;
        foreach (var root in incoming)
        {
            var key = (root.Provider, root.ProjectId);
            string? pin;
            if (!string.IsNullOrWhiteSpace(root.PinnedFileId))
            {
                pin = root.PinnedFileId.Trim();
            }
            else
            {
                pin = merged.TryGetValue(key, out var prior) ? prior.PinnedFileId : null;
            }

            merged[key] = new RequestedModRoot(
                root.Provider, root.ProjectId, root.Enabled, pin);
        }

        return merged.Values
            .OrderBy(root => root.Provider, StringComparer.Ordinal)
            .ThenBy(root => root.ProjectId, StringComparer.Ordinal)
            .ToArray();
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
