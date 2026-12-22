using Re.Module.Sdk;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.DrgMint;

/// <summary>Registers the optional Mint integration provider. This is an independent package:
/// it does not modify DRG sources and reaches DRG only by contributing to the public
/// <c>drg/integration@2</c> contract point. The official DRG module independently enforces its
/// own limits, so this module only supplies the provider the user chose to install. It declares
/// no sandbox grants, so guest-only admission refuses it rather than running it inside a guest
/// worker.</summary>
public sealed class DrgMintModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "drg-mint";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddPlugin(DrgMintPlugin.Id, new DrgMintPlugin());
    }
}
