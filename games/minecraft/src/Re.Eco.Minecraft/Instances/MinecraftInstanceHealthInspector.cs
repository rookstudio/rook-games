using Re.Abi;

namespace Re.Eco.Minecraft.Instances;

/// <summary>A neutral, read-only health projection of one durable Minecraft instance descriptor. It
/// exposes only derived facts a product doctor needs, never the internal descriptor, so the platform
/// stays ignorant of this ecosystem's component shape.</summary>
/// <param name="InstanceId">The instance's stable id.</param>
/// <param name="LayoutOutdated">The stored layout version is older than the current one.</param>
/// <param name="InstallIncomplete">An install seal is pending, so a prior install was interrupted.</param>
/// <param name="ContentPending">The desired mod revision differs from the applied one.</param>
/// <param name="ExplicitJavaTargetMissing">An explicit Java target is set but its file is absent.</param>
/// <param name="ManagedJavaRuntimePending">Managed Java is selected and a runtime is resolved, but no
/// apply has installed it yet.</param>
/// <param name="ManagedJavaRuntimeUnresolved">Managed Java is selected but no runtime is resolved, so
/// a selection never ran.</param>
internal sealed record MinecraftInstanceHealth(
    string InstanceId,
    bool LayoutOutdated,
    bool InstallIncomplete,
    bool ContentPending,
    bool ExplicitJavaTargetMissing,
    bool ManagedJavaRuntimePending,
    bool ManagedJavaRuntimeUnresolved);

/// <summary>Reads durable Minecraft instance descriptors and projects each to a neutral health
/// snapshot. Every read is read-only: it lists descriptors and inspects an explicit Java target's
/// presence on disk, and never opens the network, stages content, or writes durable state.</summary>
internal sealed class MinecraftInstanceHealthInspector
{
    private readonly IStore _store;

    /// <summary>Creates an inspector over an active component store.</summary>
    public MinecraftInstanceHealthInspector(IStore store) =>
        _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <summary>Projects every durable instance descriptor to its neutral health snapshot, ordered
    /// by instance id. An absent or empty store yields an empty list rather than a failure.</summary>
    public async Task<IReadOnlyList<MinecraftInstanceHealth>> ReadAsync(
        CancellationToken ct = default)
    {
        var instances = await new MinecraftInstanceRegistry(_store).ListAsync(ct)
            .ConfigureAwait(false);
        var health = new List<MinecraftInstanceHealth>(instances.Count);
        foreach (var instance in instances)
            health.Add(await ProjectAsync(instance, ct).ConfigureAwait(false));
        return health;
    }

    /// <summary>Projects one descriptor, reading the durable managed Java generations only for a
    /// Managed instance so the managed-runtime install state is derived from persisted state, never
    /// the network or a filesystem probe.</summary>
    private async Task<MinecraftInstanceHealth> ProjectAsync(
        MinecraftInstance instance,
        CancellationToken ct)
    {
        var (managedPending, managedUnresolved) =
            await ManagedJavaAsync(instance, ct).ConfigureAwait(false);
        var packPending = await PackPendingAsync(instance, ct).ConfigureAwait(false);
        return new MinecraftInstanceHealth(
            instance.Id,
            instance.LayoutVersion < MinecraftInstance.CurrentLayoutVersion,
            instance.Install.PendingSeal is not null,
            instance.DesiredModRevision != instance.Install.AppliedModRevision || packPending,
            instance.Java.Mode == MinecraftJavaMode.Explicit
                && !string.IsNullOrWhiteSpace(instance.Java.Target)
                && !File.Exists(instance.Java.Target),
            managedPending,
            managedUnresolved);
    }

    /// <summary>Whether a desired pack generation has been imported but no apply has activated it, so
    /// its content is pending exactly as an ahead-of-applied mod revision is. The pack desired-state
    /// is its own durable component, written by an import before the instance records any pack
    /// provenance, so it is read directly rather than gated on the descriptor.</summary>
    private async Task<bool> PackPendingAsync(MinecraftInstance instance, CancellationToken ct)
    {
        var pack = await _store
            .GetAsync<Packs.MinecraftPackDesiredState>(
                new EntityRef(Packs.MinecraftPackDesiredState.ComponentId, instance.Id), ct)
            .ConfigureAwait(false);
        return pack?.Pending is not null;
    }

    /// <summary>The managed Java install state, derived from durable generations: a resolved runtime
    /// that no apply has activated is pending; managed mode with no generation at all never ran a
    /// selection. Both are false for a non-Managed instance.</summary>
    private async Task<(bool Pending, bool Unresolved)> ManagedJavaAsync(
        MinecraftInstance instance,
        CancellationToken ct)
    {
        if (instance.Java.Mode != MinecraftJavaMode.Managed)
            return (false, false);
        var managed = await _store
            .GetAsync<Java.MinecraftManagedJavaState>(
                new EntityRef(Java.MinecraftManagedJavaState.ComponentId, instance.Id), ct)
            .ConfigureAwait(false)
            ?? new Java.MinecraftManagedJavaState();
        if (managed.Active is not null)
            return (false, false);
        return managed.Pending is not null ? (true, false) : (false, true);
    }
}
