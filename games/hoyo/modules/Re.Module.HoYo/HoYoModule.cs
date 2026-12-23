using Re.Eco.HoYo;
using Re.Module.Sdk;
using Re.Product;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.HoYo;

/// <summary>The unified HoYo family module. Every descriptor-driven behavior lives in
/// <see cref="Re.Eco.HoYo"/>; this module contributes the four HoYoPlay game descriptors, their
/// command routes and the scoped product plugins. The launcher core never references the games.
/// </summary>
public sealed class HoYoModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "hoyo";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("genshin", "Set up, update and play Genshin Impact", 34),
        new("honkai", "Set up, update and play Honkai Impact 3rd", 32),
        new("hsr", "Set up, update and play Honkai: Star Rail", 33),
        new("zzz", "Set up, update and play Zenless Zone Zero", 35),
    ];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        PayloadMetadata.Register(HoYoPayloadJsonContext.Default);
        HoYoComposition.Register(GenshinGame.Descriptor, builder, typeof(HoYoModule).Assembly);
        HoYoComposition.Register(HonkaiGame.Descriptor, builder, typeof(HoYoModule).Assembly);
        HoYoComposition.Register(HsrGame.Descriptor, builder, typeof(HoYoModule).Assembly);
        HoYoComposition.Register(ZzzGame.Descriptor, builder, typeof(HoYoModule).Assembly);
    }
}
