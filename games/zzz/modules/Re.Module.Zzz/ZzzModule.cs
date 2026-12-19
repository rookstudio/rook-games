using Re.Eco.HoYo;
using Re.Module.Sdk;
using Re.Product;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.Zzz;

/// <summary>Zenless Zone Zero's startup module. Everything descriptor-driven lives in
/// <see cref="Re.Eco.HoYo"/>; this module supplies the descriptor and the four declarative command
/// routes. The launcher core never references the game.</summary>
public sealed class ZzzModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "zzz";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("zzz", "Set up, update and play Zenless Zone Zero", 35),
    ];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        PayloadMetadata.Register(HoYoPayloadJsonContext.Default);
        HoYoComposition.Register(ZzzGame.Descriptor, builder, typeof(ZzzModule).Assembly);
    }
}
