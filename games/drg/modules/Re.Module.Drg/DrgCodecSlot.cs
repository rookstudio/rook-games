using System.Diagnostics.CodeAnalysis;
using Re.Abi;

namespace Re.Module.Drg;

/// <summary>Lazy binding of the pak codec contract runtime. The product plugin binds the host's
/// activation-time runtime during activation (falling back to the guest service bag runtime);
/// the pak codec client resolves the point fresh on every operation. An unbound slot refuses
/// resolution so <see cref="Re.Eco.Drg.DrgPakCodecClient"/> maps it to the stable
/// <c>drg.codec-unavailable</c> refusal instead of falling back to in-process native code.</summary>
internal sealed class DrgCodecSlot(IExtensionContractRuntime? serviceRuntime = null)
    : IExtensionContractRuntime
{
    private readonly object _gate = new();
    private readonly IExtensionContractRuntime? _serviceRuntime = serviceRuntime;
    private IExtensionContractRuntime? _runtime;

    /// <summary>Binds the runtime captured during activation. Absence keeps the guest service
    /// runtime when one was supplied; the slot still refuses while it has no runtime.</summary>
    public void Bind(IExtensionContractRuntime? runtime)
    {
        lock (_gate)
            _runtime = runtime ?? _serviceRuntime;
    }

    /// <summary>Clears the bound runtime during deactivation.</summary>
    public void Clear()
    {
        lock (_gate)
            _runtime = null;
    }

    /// <inheritdoc />
    public IExtensionContractPoint Resolve(ExtensionPointId point) =>
        RequireRuntime().Resolve(point);

    /// <inheritdoc />
    public bool TryResolve(
        ExtensionPointId point,
        [NotNullWhen(true)] out IExtensionContractPoint? resolved)
    {
        IExtensionContractRuntime? runtime;
        lock (_gate)
            runtime = _runtime;
        if (runtime is null)
        {
            resolved = null;
            return false;
        }
        return runtime.TryResolve(point, out resolved);
    }

    /// <inheritdoc />
    public ValueTask<ExtensionOperationReply> InvokeAsync(
        ExtensionPointId point,
        string contributionId,
        string operation,
        ReadOnlyMemory<byte> request,
        CancellationToken ct = default) =>
        RequireRuntime().InvokeAsync(point, contributionId, operation, request, ct);

    private IExtensionContractRuntime RequireRuntime()
    {
        IExtensionContractRuntime? runtime;
        lock (_gate)
            runtime = _runtime;
        return runtime ?? throw new InvalidOperationException(
            "The DRG contract runtime is not bound to this operation.");
    }
}
