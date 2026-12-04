using Re.Abi;
using Re.Application.Launching;
using Re.Eco.Hytale;
using Re.Module.Sdk;
using Re.Platform;
using Re.Platform.Local;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.Hytale;

/// <summary>Hytale's product module: external official-launcher installation, local instances,
/// offline identities, mods, worlds and a supervised offline client launch. The launcher core
/// never names the game; this module is discovered from the modules directory.</summary>
public sealed class HytaleModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "hytale";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("hytale", "Play Hytale offline; manage instances, profiles, mods and worlds", 27),
    ];

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var paths = services.Require<ProductPaths>();
        var options = services.Require<ModuleOptions>();
        var store = services.Require<IStore>();
        var javaProbe = services.Require<IJavaRuntimeProbe>();
        var launch = services.Find<LaunchWorkflow>();

        var discovery = new HytaleDiscovery(new HytaleDiscoveryOptions(
            Root: options.Setting("RL_HYTALE_ROOT"),
            GameDirectory: options.Setting("RL_HYTALE_GAME_DIR"),
            UserDataDirectory: options.Setting("RL_HYTALE_USER_DATA"),
            JavaExecutable: options.Setting("RL_HYTALE_JAVA")));
        var state = new HytaleState(store, Path.Combine(paths.Data, "hytale"));
        var game = new HytaleGame(state, discovery, javaProbe);
        var ecosystem = new HytalePlugin(game);

        builder.AddGame(new HytaleGameStatus(game));
        builder.AddPlugin(HytalePlugin.Id, ecosystem);
        builder.AddPlugin(
            HytaleProductPlugin.Id,
            new HytaleProductPlugin(
                game,
                ecosystem.Launch,
                launch,
                options.MachineReadable));
        builder.AddDoctorProbe(new HytaleDoctorProbe(game));
    }
}
