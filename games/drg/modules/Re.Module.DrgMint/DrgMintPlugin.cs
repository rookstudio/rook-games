using Re.Abi;
using Re.Eco.Drg;

namespace Re.Module.DrgMint;

/// <summary>Exports the Mint integration plan through the plugin broker. The export is late-bound,
/// so the DRG product plugin sees it even though this module registers afterwards.</summary>
internal sealed class DrgMintPlugin : IPlugin
{
    internal static readonly PluginId Id = new("re.product.drg-mint");

    public void Configure(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Contribute<IDrgIntegrationProvider>(
            DrgIntegrationPoint.Id, new DrgMintProvider());
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) =>
        Task.CompletedTask;
}
