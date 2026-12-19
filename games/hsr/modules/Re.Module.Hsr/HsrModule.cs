using Re.Eco.HoYo;
using Re.Module.Sdk;
using Re.Product;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.Hsr;

/// <summary>Honkai: Star Rail's startup module. Everything descriptor-driven lives in
/// <see cref="Re.Eco.HoYo"/>; this module supplies the descriptor and the four declarative command
/// routes. The launcher core never references the game.</summary>
public sealed class HsrModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "hsr";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("hsr", "Set up, update and play Honkai: Star Rail", 33),
    ];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        PayloadMetadata.Register(HoYoPayloadJsonContext.Default);
        HoYoComposition.Register(HsrGame.Descriptor, builder, typeof(HsrModule).Assembly);
    }
}
