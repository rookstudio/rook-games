using Re.Eco.Drg;
using Re.Module.Sdk;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.DrgMint;

/// <summary>Registers the Mint integration provider. The official module independently enforces
/// its own limits; this module only supplies the provider that the user chose to install.</summary>
public sealed class DrgMintModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "drg-mint";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.Provide<IDrgIntegrationProvider>(new DrgMintProvider());
    }
}
