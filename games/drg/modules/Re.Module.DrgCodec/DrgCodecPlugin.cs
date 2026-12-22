using Re.Abi;
using Re.Eco.Drg;

namespace Re.Module.DrgCodec;

/// <summary>Contributes the host-trusted pak codec handler to the DRG-owned contract point. The
/// point is declared by the DRG module, so the contribution is late-bound and the codec module
/// can be installed without changing the game module.</summary>
internal sealed class DrgCodecPlugin(string cacheRoot) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.drg-codec");

    public void Configure(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Contribute(
            DrgPakCodecContract.Id,
            new ExtensionContractContribution(
                DrgCodecContract.DescriptorText,
                (operation, request, ct) =>
                    DrgCodecContract.HandleAsync(cacheRoot, operation, request, ct)),
            new ContributionMeta(0, "DRG pak codec for inspect, extract and pack")
            {
                Id = "pak-codec",
            });
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) =>
        Task.CompletedTask;
}
