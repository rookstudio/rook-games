using Re.Eco.HoYo;
using Re.Module.Sdk;
using Re.Product;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.Genshin;

/// <summary>Genshin Impact's startup module. Everything descriptor-driven lives in
/// <see cref="Re.Eco.HoYo"/>; this module supplies the descriptor and the four declarative command
/// routes. The launcher core never references the game.</summary>
public sealed class GenshinModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "genshin";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("genshin", "Set up, update and play Genshin Impact", 34),
    ];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        PayloadMetadata.Register(HoYoPayloadJsonContext.Default);
        HoYoComposition.Register(GenshinGame.Descriptor, builder, typeof(GenshinModule).Assembly);
    }
}
