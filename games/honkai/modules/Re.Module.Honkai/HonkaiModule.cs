using Re.Eco.HoYo;
using Re.Module.Sdk;
using Re.Product;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.Honkai;

/// <summary>Honkai Impact 3rd's startup module. Everything descriptor-driven lives in
/// <see cref="Re.Eco.HoYo"/>; this module supplies the descriptor and the four declarative command
/// routes. The launcher core never references the game.</summary>
public sealed class HonkaiModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "honkai";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("honkai", "Set up, update and play Honkai Impact 3rd", 32),
    ];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        PayloadMetadata.Register(HoYoPayloadJsonContext.Default);
        HoYoComposition.Register(HonkaiGame.Descriptor, builder, typeof(HonkaiModule).Assembly);
    }
}
