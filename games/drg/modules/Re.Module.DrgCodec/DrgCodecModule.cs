using Re.Module.Sdk;
using Re.Platform.Local;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.DrgCodec;

/// <summary>Official host-trusted pak codec add-on for Deep Rock Galactic. It contributes no
/// commands and no game card; it only supplies the native pak codec implementation behind
/// <see cref="Re.Eco.Drg.DrgPakCodecContract"/>.</summary>
public sealed class DrgCodecModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "drg-codec";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var paths = builder.Services.Require<ProductPaths>();
        builder.AddPlugin(
            DrgCodecPlugin.Id,
            new DrgCodecPlugin(Path.Combine(paths.Cache, "drg-codec")));
    }
}
