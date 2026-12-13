using Re.Abi;
using Re.Eco.Drg;

namespace Re.Module.Drg;

/// <summary>The handoff between the DRG product plugin's point view and the integrator constructed
/// during module registration. The first provider is cached so a status or launch path cannot
/// observe a different provider than the build that preceded it.</summary>
internal sealed class DrgIntegrationSlot
{
    private IExtensionPoint<IDrgIntegrationProvider>? _point;
    private IDrgIntegrationProvider? _provider;

    /// <summary>Binds the slot to the owner's live point during activation. A null point means the
    /// point was not declared; that is absence, not a conflict.</summary>
    public void Bind(IExtensionPoint<IDrgIntegrationProvider>? point)
    {
        _point = point;
        _provider = null;
    }

    /// <summary>The point-level status, or Ready when no owner point is bound.</summary>
    public ExtensionPointStatus Status => _point?.Status ?? ExtensionPointStatus.Ready;

    /// <summary>The first provider that resolved, or null when no extension supplied one.</summary>
    public IDrgIntegrationProvider? Provider
    {
        get
        {
            if (_provider is not null)
                return _provider;
            if (_point is not null
                && _point.TryGetSingle(out var only)
                && only is not null)
            {
                _provider = only.Value;
            }
            return _provider;
        }
    }

    /// <summary>True when the point refused candidates or could not resolve them. A caller must
    /// fail before writing rather than silently falling back to a plain pak.</summary>
    public bool IsBlocked => Status != ExtensionPointStatus.Ready;
}
