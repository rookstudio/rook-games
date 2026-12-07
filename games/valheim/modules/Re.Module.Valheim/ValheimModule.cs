using System.Net.Http;
using Re.Eco.Valheim;
using Re.GameKit;
using Re.Platform;
using Re.Module.Sdk;
using Re.Platform.Local;
using Re.Product.Sharing;
using Re.Steam;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.Valheim;

/// <summary>Valheim's Steam-backed module. It owns native launch, the BepInEx loader and
/// Thunderstore packages; the platform core and the GUI do not name the game.</summary>
public sealed class ValheimModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "valheim";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("valheim", "Install, launch and mod Valheim", 26),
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
            [ValheimSteam.AppId],
            new SteamDiscoveryOptions(Root: steamRoot));
        var discovery = environment is null
            ? SteamEnvironment.Describe(new SteamDiscoveryOptions(Root: steamRoot))
            : new SteamDiscoveryReport(
                environment.Root,
                environment.SearchedRoots,
                environment.Libraries.Select(library => library.Root).ToArray(),
                environment.DiscoveryDetail);
        var app = environment?.FindApp(ValheimSteam.AppId);
        var layout = ValheimLayout.Create(
            Path.Combine(paths.Data, "valheim"), app?.InstallDirectory);
        Func<bool>? gameRunning = processes is null
            ? null
            : () => ProcessProbe.IsRunning(processes, ValheimProcess.Names);
        var loader = new BepInExLoader(layout, gameRunning);
        var workspace = services.Find<Re.Kernel.KernelWorkspace>()
            ?? new Re.Kernel.KernelWorkspace(Path.Combine(paths.Data, "valheim", "kernel"));
        var reconciliation = services.Find<Re.Application.Reconciliation.ReconciliationWorkflow>();
        var launchWorkflow = services.Find<Re.Application.Launching.LaunchWorkflow>();
        var plan = new ValheimPlan(layout);
        var profiles = new ValheimProfiles(
            layout,
            loader,
            new ValheimKernelProfileWriter(layout, workspace, plan, reconciliation),
            isGameRunning: gameRunning);
        var client = new ThunderstoreClient(http);
        var mods = new ValheimMods(layout, client, loader, profiles, gameRunning);
        var game = new ValheimGame(
            layout, environment, discovery, loader, profiles, processes: processes);
        var ecosystem = new ValheimPlugin(layout, game, gameRunning, plan);
        var handoff = new ValheimSteamHandoff(
            game,
            environment is null ? null : new SteamClient(environment),
            gameRunning);
        if (services.Find<NetplayGameRegistry>() is { } netplay)
        {
            var registered = netplay.Find(ValheimNetplayGame.Id);
            if (registered is null)
            {
                netplay.Register(new ValheimNetplayGame(handoff.LaunchAsync));
            }
            else if (!string.Equals(
                         registered.GetType().FullName,
                         typeof(ValheimNetplayGame).FullName,
                         StringComparison.Ordinal))
            {
                // Conformance re-runs Register against the live services; a staged module also
                // observes the installed adapter as a same-named type from its own load context.
                throw new InvalidOperationException(
                    $"A different netplay adapter already claims game '{ValheimNetplayGame.Id}'.");
            }
        }

        builder.AddPlugin(ValheimPlugin.Id, ecosystem);
        builder.AddShareGame(
            new ValheimShareGame(profiles, mods, layout, loader, gameRunning));

        builder.AddGame(new ValheimGameStatus(game));
        builder.AddPlugin(
            ValheimProductPlugin.Id,
            new ValheimProductPlugin(
                game, loader, mods, profiles, handoff, client, options.Progress,
                ecosystem, launchWorkflow));
    }
}
