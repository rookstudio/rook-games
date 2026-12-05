using System.Net.Http;
using Re.Eco.Drg;
using Re.GameKit;
using Re.Module.Sdk;
using Re.Platform;
using Re.Platform.Local;
using Re.Steam;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.Drg;

/// <summary>Deep Rock Galactic's Steam-backed module. It owns the external pak integration and
/// named profiles; Steam owns install, updates, Proton and the process.</summary>
public sealed class DrgModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "drg";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("drg", "Set up, launch and mod Deep Rock Galactic through Steam", 27),
    ];

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var http = services.Require<HttpClient>();
        var paths = services.Require<ProductPaths>();
        var options = services.Require<ModuleOptions>();
        var processes = services.Find<IProcessQuery>();

        var steamRoot = options.Setting("RELIB_STEAM_ROOT")
            ?? options.Setting("RL_STEAM_ROOT");
        var environment = SteamEnvironment.Discover(
            [DrgSteam.AppId],
            new SteamDiscoveryOptions(Root: steamRoot));
        var discovery = environment is null
            ? SteamEnvironment.Describe(new SteamDiscoveryOptions(Root: steamRoot))
            : new SteamDiscoveryReport(
                environment.Root,
                environment.SearchedRoots,
                environment.Libraries.Select(library => library.Root).ToArray(),
                environment.DiscoveryDetail);
        var app = environment?.FindApp(DrgSteam.AppId);
        var layout = DrgLayout.Create(
            Path.Combine(paths.Data, "drg"), app?.InstallDirectory);
        Func<bool> running = processes is null
            ? DrgProcess.IsRunning
            : () => ProcessProbe.IsRunning(processes, DrgSteam.ProcessNames);
        var profiles = new DrgProfiles(layout);
        var integrator = new DrgIntegrator(
            layout,
            running,
            () => environment?.FindApp(DrgSteam.AppId)?.BuildId);
        var mods = new DrgMods(layout, profiles, integrator, http, running);
        var game = new DrgGame(layout, environment, discovery, profiles, integrator, running);
        var steam = environment is null ? null : new SteamClient(environment);
        var launch = new DrgLaunch(game, steam, running);
        var ecosystem = new DrgPlugin(layout);

        builder.AddPlugin(DrgPlugin.Id, ecosystem);
        builder.AddGame(new DrgGameStatus(game));
        builder.AddDoctorProbe(new DrgDoctorProbe(game));
        builder.AddPlugin(
            DrgProductPlugin.Id,
            new DrgProductPlugin(game, profiles, mods, integrator, launch, steam));
    }
}
