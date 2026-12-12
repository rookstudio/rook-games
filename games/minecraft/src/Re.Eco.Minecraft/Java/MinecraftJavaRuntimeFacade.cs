using Re.Abi;
using Re.Eco.Minecraft.Instances;
using ReLib.Engine.Abstractions.Java;

namespace Re.Eco.Minecraft.Java;

/// <summary>Validates installed Java through ReLib before persisting an instance policy.</summary>
internal sealed class MinecraftJavaRuntimeFacade(
    MinecraftInstanceRegistry registry,
    MinecraftEngine engine,
    MinecraftManagedJavaRegistry? managed = null)
{
    public Task<MinecraftJavaInspection> SetAsync(
        string instanceId,
        string? target,
        CancellationToken ct = default)
    {
        if (target is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(target);
        var mode = target is null
            ? MinecraftJavaMode.Automatic
            : MinecraftJavaMode.Explicit;
        return SelectAndSaveAsync(instanceId, mode, target, ct);
    }

    /// <summary>Selects the managed Java policy for one instance: it resolves a durable runtime
    /// generation over the network, records it as the pending desired state, and writes the Managed
    /// policy with the resolved required major. It materializes nothing on disk — a later apply
    /// fetches the generation and confirms it active. Refused when this build has no managed
    /// registry.</summary>
    public async Task<MinecraftJavaInspection> SetManagedAsync(
        string instanceId,
        CancellationToken ct = default)
    {
        if (managed is null)
            throw new NotSupportedException(
                "Managed Java is not available in this build.");

        var pending = await managed.PrepareAsync(instanceId, ct).ConfigureAwait(false);
        var generation = pending.Generation;
        var policy = new MinecraftJavaPolicy(
            MinecraftJavaMode.Managed, Target: null, generation.MajorVersion);
        await registry.SetJavaAsync(instanceId, policy, ct).ConfigureAwait(false);
        return new MinecraftJavaInspection(
            instanceId,
            MinecraftJavaMode.Managed,
            generation.ExecutableTarget,
            generation.MajorVersion);
    }

    /// <summary>Promotes an instance's pending managed generation to active once an apply has
    /// materialized exactly it. Refused when this build has no managed registry.</summary>
    public async Task<MinecraftJavaInspection> ConfirmManagedAsync(
        string instanceId,
        long revision,
        string generation,
        CancellationToken ct = default)
    {
        if (managed is null)
            throw new NotSupportedException(
                "Managed Java is not available in this build.");

        var state = await managed.ConfirmAppliedAsync(instanceId, revision, generation, ct)
            .ConfigureAwait(false);
        var active = state.Active
            ?? throw new InvalidOperationException(
                "The confirmed managed Java generation is not active.");
        return new MinecraftJavaInspection(
            instanceId,
            MinecraftJavaMode.Managed,
            active.ExecutableTarget,
            active.MajorVersion);
    }

    /// <summary>The pending managed generation for one instance, or null when none is prepared or
    /// the build has no managed registry. Lets a caller drive an apply then confirm the exact
    /// revision and generation it prepared.</summary>
    public async Task<PendingManagedJavaRevision?> PendingManagedAsync(
        string instanceId,
        CancellationToken ct = default)
    {
        if (managed is null)
            return null;
        var state = await managed.GetAsync(instanceId, ct).ConfigureAwait(false);
        return state.Pending is { } generation
            ? new PendingManagedJavaRevision(state, generation)
            : null;
    }

    /// <summary>Checks the saved policy without changing the descriptor.</summary>
    public async Task<MinecraftJavaInspection> InspectAsync(
        string instanceId,
        CancellationToken ct = default)
    {
        var resolved = await ResolveAsync(instanceId, ct).ConfigureAwait(false);
        var policy = resolved.Instance.Java;

        // A managed instance is diagnosed against its durable desired state, not a live discovery:
        // its executable is the confined generation target, and an unresolved or not-yet-installed
        // runtime is reported rather than silently discovered.
        if (policy.Mode == MinecraftJavaMode.Managed)
        {
            var pending = managed is null
                ? null
                : await managed.GetAsync(instanceId, ct).ConfigureAwait(false);
            var generation = pending?.Active ?? pending?.Pending;
            return new MinecraftJavaInspection(
                instanceId,
                MinecraftJavaMode.Managed,
                generation?.ExecutableTarget
                    ?? "no managed runtime is resolved yet; run java select managed",
                generation?.MajorVersion ?? policy.RequiredMajor);
        }

        if (policy.Mode is not (MinecraftJavaMode.Automatic or MinecraftJavaMode.Explicit))
            throw new NotSupportedException($"Java mode '{policy.Mode}' is not supported.");

        var target = policy.Mode == MinecraftJavaMode.Explicit ? policy.Target : null;
        return await SelectAsync(resolved, policy.Mode, target, ct).ConfigureAwait(false);
    }

    private async Task<MinecraftJavaInspection> SelectAndSaveAsync(
        string instanceId,
        MinecraftJavaMode mode,
        string? target,
        CancellationToken ct)
    {
        var resolved = await ResolveAsync(instanceId, ct).ConfigureAwait(false);
        var inspection = await SelectAsync(resolved, mode, target, ct).ConfigureAwait(false);
        var policy = new MinecraftJavaPolicy(mode, target, inspection.RequiredMajor);
        await registry.SetJavaAsync(resolved.Instance.Id, policy, ct).ConfigureAwait(false);
        return inspection;
    }

    private async Task<MinecraftJavaInspection> SelectAsync(
        ResolvedMinecraftInstance resolved,
        MinecraftJavaMode mode,
        string? target,
        CancellationToken ct)
    {
        var profile = await engine.ResolveAsync(resolved.Roots, resolved.Instance.Components, ct).ConfigureAwait(false);
        using var client = engine.Create();
        var selected = await client.SelectJavaAsync(profile, target, ct).ConfigureAwait(false);
        int? requiredMajor = profile.JavaRequirement?.MajorVersions.Count == 1
            ? profile.JavaRequirement.MajorVersions[0]
            : null;
        return new MinecraftJavaInspection(
            resolved.Instance.Id,
            mode,
            selected.JavaPath,
            requiredMajor);
    }

    private async Task<ResolvedMinecraftInstance> ResolveAsync(
        string instanceId,
        CancellationToken ct)
    {
        var subject = new EntityRef(MinecraftPlugin.Kind, instanceId);
        return await new MinecraftInstanceResolver(registry)
            .ResolveAsync(subject, adoptLegacy: false, ct)
            .ConfigureAwait(false);
    }
}

/// <summary>Safe Java-selection details suitable for doctor and inspect surfaces.</summary>
internal sealed record MinecraftJavaInspection(
    string InstanceId,
    MinecraftJavaMode Mode,
    string SelectedJavaPath,
    int? RequiredMajor);
