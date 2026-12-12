using Re.Abi;
using Re.Eco.Minecraft.Instances;

namespace Re.Eco.Minecraft.Packs;

/// <summary>Durable per-instance pack desired-state workflow. An import inspects an archive purely
/// (no bytes placed), resolves the desired generation against current durable state, and records it
/// Pending; a confirm promotes that pending generation to Active after an apply materialized it. The
/// reconciler plans a pack's downloads from this state alone, so a re-plan after a successful import
/// names the same steps rather than re-inspecting the archive.</summary>
internal sealed class MinecraftPackRegistry
{
    private readonly IStore _store;
    private readonly MinecraftInstanceRegistry _instances;

    // Reports whether an instance-relative fs target already holds bytes on disk in the live
    // instance, given the logical target the layout resolves. Null in a build with no materialized
    // world (or a pure test), where an import cannot see the disk and so trusts what the archive
    // declares. Whether a file pre-exists is instance-local and never enters a generation's identity.
    private readonly Func<string, bool>? _instanceFileExists;

    public MinecraftPackRegistry(
        IStore store,
        MinecraftInstanceRegistry instances,
        Func<string, bool>? instanceFileExists = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _instances = instances ?? throw new ArgumentNullException(nameof(instances));
        _instanceFileExists = instanceFileExists;
    }

    public async Task<MinecraftPackDesiredState?> GetAsync(
        string instanceId,
        CancellationToken ct = default)
    {
        _ = await InstanceAsync(instanceId, ct).ConfigureAwait(false);
        return await _store.GetAsync<MinecraftPackDesiredState>(Entity(instanceId), ct)
            .ConfigureAwait(false);
    }

    /// <summary>Resolves the desired generation from an inspected pack against current durable state
    /// and records it Pending. Pure desired state: no bytes are placed and no effect is issued, so an
    /// apply is the caller's reconciliation, never issued here.</summary>
    public async Task<PendingPackRevision> ImportAsync(
        string instanceId,
        InspectedPack pack,
        PackImportOptions? options = null,
        PackProvenance? provenance = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(pack);
        var instance = await InstanceAsync(instanceId, ct).ConfigureAwait(false);
        var current = await _store.GetAsync<MinecraftPackDesiredState>(Entity(instance.Id), ct)
            .ConfigureAwait(false);
        // Detect which override targets already hold bytes in the live instance, so the planner's
        // replacement-consent gate reflects the instance being written and not only what the archive
        // declares. An archive-declared existing target is honoured too, so the union is what the
        // planner sees.
        var probed = MarkExistingOverrides(pack, instance.StorageRoot);
        var pending = PackDesiredStatePlanner.PlanImport(probed, current, options);
        if (provenance is not null)
        {
            // A caller that resolved the pack over the network knows its real provider identity; the
            // archive only declares a slug. Record the resolved identity with the pending revision so
            // a daemon confirm promotes the same identity the inline path writes to the instance.
            pending = pending with
            {
                State = pending.State with { Provenance = provenance },
            };
        }

        await _store.SetAsync(Entity(instance.Id), pending.State, ct).ConfigureAwait(false);
        return pending;
    }

    private InspectedPack MarkExistingOverrides(InspectedPack pack, string storageRoot)
    {
        if (_instanceFileExists is null || pack.Overrides.Count == 0)
            return pack;
        var overrides = pack.Overrides
            .Select(item => item.ExistingTarget
                    || _instanceFileExists(Layout.Target(storageRoot, item.Target))
                ? item with { ExistingTarget = true }
                : item)
            .ToArray();
        return pack with { Overrides = overrides };
    }

    /// <summary>The override-admission steps for one instance's generation, resolved against the
    /// instance's own storage root so each write lands inside the instance it belongs to. Empty when
    /// the generation carries no overrides. The caller stages these from the local archive the import
    /// named; they are deliberately not part of the reconciler's repeatable plan, whose bytes all
    /// have a published address, because an override's bytes live only in that archive.</summary>
    public async Task<IReadOnlyList<Re.Vocab.Core.PlannedStep>> OverrideStepsAsync(
        string instanceId,
        PackGenerationRecipe recipe,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        var instance = await InstanceAsync(instanceId, ct).ConfigureAwait(false);
        return PackOverrideSteps.Build(recipe, instance.StorageRoot);
    }

    /// <summary>Confirms a pending pack revision applied, promoting it to active. The generation an
    /// apply confirmed materialized is the only one a launch trusts.</summary>
    public async Task<MinecraftPackDesiredState> ConfirmAppliedAsync(
        string instanceId,
        long revision,
        string generation,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(generation);
        var instance = await InstanceAsync(instanceId, ct).ConfigureAwait(false);
        var current = await _store.GetAsync<MinecraftPackDesiredState>(Entity(instance.Id), ct)
            .ConfigureAwait(false);
        var pending = current?.Pending;
        if (current is null || pending is null || current.Revision != revision
            || !string.Equals(pending.Generation, generation, StringComparison.Ordinal))
        {
            throw new PackActivationException(
                $"Pending pack revision {revision} with generation '{generation}' was not found.");
        }

        var activated = current with { Active = pending, Pending = null, ActiveGeneration = generation };
        await _store.SetAsync(Entity(instance.Id), activated, ct).ConfigureAwait(false);
        return activated;
    }

    private async Task<MinecraftInstance> InstanceAsync(string instanceId, CancellationToken ct) =>
        await _instances.GetAsync(instanceId, ct).ConfigureAwait(false)
        ?? throw new MinecraftInstanceNotFoundException(instanceId);

    private static EntityRef Entity(string instanceId) =>
        new(MinecraftPackDesiredState.ComponentId, instanceId);
}
