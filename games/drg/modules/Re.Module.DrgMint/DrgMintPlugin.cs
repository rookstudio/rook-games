using Re.Abi;
using Re.Eco.Drg;

namespace Re.Module.DrgMint;

/// <summary>Exports the Mint integration contract contribution through the plugin broker. This
/// module is an independent package: it cannot change DRG source and is late-bound through the
/// public point declared by the DRG product plugin.</summary>
internal sealed class DrgMintPlugin : IPlugin
{
    internal static readonly PluginId Id = new("re.product.drg-mint");

    public void Configure(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Contribute(
            DrgIntegrationPoint.Id,
            new ExtensionContractContribution(
                DrgMintContract.DescriptorText,
                DrgMintContract.HandleAsync),
            new ContributionMeta(0, "DRG Mint cooked-asset plan and runtime file")
            {
                Id = "mint",
            });
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) =>
        Task.CompletedTask;
}
