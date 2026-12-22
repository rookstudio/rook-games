using Re.Abi;
using Re.Eco.Drg;

namespace Re.Module.Drg;

/// <summary>The handoff between the DRG product plugin's contract consumer and the integrator
/// constructed during module registration. The runtime is bound from the activation context (or
/// the guest module service bag), the point is resolved fresh per operation and the last
/// resolved snapshot is cached with safe refresh/clear on deactivation.</summary>
internal sealed class DrgIntegrationSlot(IExtensionContractRuntime? serviceRuntime = null)
    : IDrgIntegrationSource
{
    private readonly object _gate = new();
    private readonly IExtensionContractRuntime? _serviceRuntime = serviceRuntime;
    private IExtensionContractRuntime? _runtime;
    private DrgIntegrationSnapshot _cached = DrgIntegrationSnapshot.NoProvider;
    private long _generation;

    /// <summary>The last snapshot resolved by this slot, for diagnostics and tests.</summary>
    internal DrgIntegrationSnapshot CachedSnapshot
    {
        get
        {
            lock (_gate)
                return _cached;
        }
    }

    /// <summary>Binds the owner's contract runtime during activation and refreshes once. A null
    /// runtime falls back to the guest module service runtime when present; absence is the valid
    /// no-provider state.</summary>
    public async ValueTask BindAsync(
        IExtensionContractRuntime? runtime,
        CancellationToken ct = default)
    {
        IExtensionContractRuntime? effective;
        long generation;
        lock (_gate)
        {
            effective = runtime ?? _serviceRuntime;
            _runtime = effective;
            _generation++;
            generation = _generation;
            _cached = DrgIntegrationSnapshot.NoProvider;
        }
        if (effective is null)
            return;
        var snapshot = await new DrgIntegrationContractClient(effective)
            .SnapshotAsync(ct)
            .ConfigureAwait(false);
        lock (_gate)
        {
            if (_generation == generation)
                _cached = snapshot;
        }
    }

    /// <summary>Clears the bound runtime and cached snapshot during deactivation. An in-flight
    /// refresh from an older generation cannot repopulate the cache.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _runtime = null;
            _generation++;
            _cached = DrgIntegrationSnapshot.NoProvider;
        }
    }

    /// <summary>Resolves the point fresh and refreshes the cached snapshot. A point that is not
    /// declared or has no visible provider yields the valid no-provider state; conflicts and
    /// misconfigurations stay refused snapshots.</summary>
    public async ValueTask<DrgIntegrationSnapshot> SnapshotAsync(
        CancellationToken ct = default)
    {
        IExtensionContractRuntime? runtime;
        long generation;
        lock (_gate)
        {
            runtime = _runtime;
            generation = _generation;
        }
        if (runtime is null)
            return DrgIntegrationSnapshot.NoProvider;
        var snapshot = await new DrgIntegrationContractClient(runtime)
            .SnapshotAsync(ct)
            .ConfigureAwait(false);
        lock (_gate)
        {
            if (_generation == generation)
                _cached = snapshot;
        }
        return snapshot;
    }

    /// <inheritdoc />
    public ValueTask<DrgIntegrationExport> ExportAsync(
        string targetDirectory,
        CancellationToken ct = default) =>
        new DrgIntegrationContractClient(RequireRuntime()).ExportAsync(targetDirectory, ct);

    /// <inheritdoc />
    public ValueTask ApplyEditAsync(
        string edit,
        string assetPath,
        CancellationToken ct = default) =>
        new DrgIntegrationContractClient(RequireRuntime()).ApplyEditAsync(edit, assetPath, ct);

    private IExtensionContractRuntime RequireRuntime()
    {
        lock (_gate)
        {
            return _runtime ?? throw new DrgIntegrationException(
                "drg.provider-unavailable",
                "The DRG integration point is not bound to a contract runtime.");
        }
    }
}
