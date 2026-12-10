using System.Net.Http;
using Re.Abi;
using Re.Eco.Honkai;
using Re.Module.Sdk;
using Re.Platform;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.Honkai;

/// <summary>Honkai Impact 3rd's startup module. It owns local discovery, the mandatory HYP version
/// check, read-only structure verification and a consented Play that hands updates to HoYoPlay or
/// Steam. The launcher core never references the game.</summary>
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
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var http = services.Require<HttpClient>();
        var store = services.Require<IStore>();
        var environment = services.Require<IPlatformEnvironment>();
        var options = services.Require<ModuleOptions>();

        var platform = services.Find<IHonkaiPlatform>()
            ?? new HonkaiSystemPlatform(environment);
        var settings = new HonkaiSettingsStore(store);
        var discovery = new HonkaiDiscovery(
            platform,
            settings,
            options.Setting("RL_HONKAI_DIR"),
            options.Setting("RL_HOYOPLAY_DIR"));
        var versions = new HonkaiVersionSource(http);
        var update = new HonkaiClientUpdate(discovery, settings, versions);
        var verify = new HonkaiClientVerify(discovery, platform);
        var launcher = new HonkaiLauncherFinder(discovery, platform);
        var gate = services.Find<IGameUpdateGate>();

        builder.AddGame(new HonkaiGameStatus(discovery, update, verify, platform));
        builder.AddPlugin(
            HonkaiProductPlugin.Id,
            new HonkaiProductPlugin(discovery, settings, launcher, platform, gate));
    }
}
