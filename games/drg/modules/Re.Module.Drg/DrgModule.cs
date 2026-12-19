using System.Net.Http;
using Re.Application;
using Re.Eco.Drg;
using Re.GameKit;
using Re.Module.Sdk;
using Re.Platform;
using Re.Platform.Local;
using Re.Product;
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
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        PayloadMetadata.Register(DrgPayloadJsonContext.Default);
        var services = builder.Services;
        var http = services.Require<HttpClient>();
        var paths = services.Require<ProductPaths>();
        var options = services.Require<ModuleOptions>();
        var processes = services.Find<IProcessQuery>();
        var externalPlays = services.Find<IExternalPlaySessions>();

        var steamRoot = options.Setting("RELIB_STEAM_ROOT")
            ?? options.Setting("RL_STEAM_ROOT");
        var steamOptions = new SteamDiscoveryOptions(Root: steamRoot);
        // Both calls share Re.Steam's short discovery cache keyed by the same normalized
        // options, so the missing-Steam report never repeats the root or library scan.
        var environment = SteamEnvironment.Discover([DrgSteam.AppId], steamOptions);
        var discovery = environment is null
            ? SteamEnvironment.Describe(steamOptions)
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
        var build = options.GameProgress is null
            ? null
            : new DelegateProgress<DrgBuildProgress>(update => options.Report(
                new GameProgress(
                    "drg.mod.build",
                    update.Stage,
                    update.Total > 0 ? (double)update.Completed / update.Total : 0,
                    CompletedItems: update.Completed,
                    TotalItems: update.Total,
                    CurrentItem: update.Item)));
        var integration = new DrgIntegrationSlot();
        services.Provide(integration);
        var integrator = new DrgIntegrator(
            layout,
            running,
            () => environment?.FindApp(DrgSteam.AppId)?.BuildId,
            build,
            () => integration.Provider,
            () => integration.Status);
        var deployment = new DrgContentDeployment(layout, integrator, running);
        var transfer = options.GameProgress is null
            ? null
            : new DelegateProgress<DrgTransferProgress>(update => options.Report(
                new GameProgress(
                    update.Stage,
                    "Downloading mod",
                    update.TotalBytes > 0
                        ? (double)update.CompletedBytes / update.TotalBytes
                        : 0,
                    CompletedBytes: update.CompletedBytes,
                    TotalBytes: update.TotalBytes,
                    CurrentItem: update.Item)));
        var mods = new DrgMods(
            layout,
            profiles,
            integrator,
            http,
            running,
            options.Setting("RL_MODIO_TOKEN"),
            transfer,
            applyOverride: (profile, force, ct) =>
                deployment.ApplyProfileAsync(profile, force, progress: null, ct),
            uninstallOverride: (force, ct) => deployment.UninstallAsync(force, ct));
        var game = new DrgGame(layout, environment, discovery, profiles, integrator, running);
        var backups = new DrgBackupGame(layout, http, options.Setting("RL_MODIO_TOKEN"));
        var steam = environment is null ? null : new SteamClient(environment);
        var launch = new DrgLaunch(game, steam, running);
        var ecosystem = new DrgPlugin(layout);
        var content = new DrgContentGame(
            profiles,
            mods,
            async ct => await deployment.ApplyProfileAsync(
                profiles.ActiveName ?? DrgProfiles.DefaultName,
                force: false,
                progress: null,
                ct).ConfigureAwait(false));

        builder.AddPlugin(DrgPlugin.Id, ecosystem);
        builder.AddGame(new DrgGameStatus(
            game, backups, content, new DrgContentUpdateGame(mods, profiles), deployment),
            DrgProductPlugin.Id);
        builder.AddDoctorProbe(new DrgDoctorProbe(game));
        builder.AddPlugin(
            DrgProductPlugin.Id,
            new DrgProductPlugin(
                game, profiles, mods, integrator, launch, steam, integration, deployment,
                services.Find<IGameLaunchGate>(), externalPlays));
    }

    private sealed class DelegateProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
