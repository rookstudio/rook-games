using System.Net.Http;
using Re.Abi;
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
        var handoff = services.Find<IExternalHandoff>();
        var selectedFiles = services.Find<ISelectedFileAccess>();

        var steamRoot = options.Setting("RELIB_STEAM_ROOT")
            ?? options.Setting("RL_STEAM_ROOT");
        // Only use platform-provided discovery hints. Guests without them still require
        // an explicit root; a configured root always takes precedence over discovery.
        var platform = services.Find<IPlatformEnvironment>();
        var home = platform?.GetEnvironmentVariable("HOME") ?? platform?.GetEnvironmentVariable("USERPROFILE");
        var dataHome = platform?.GetEnvironmentVariable("XDG_DATA_HOME");
        var canDiscover = !string.IsNullOrWhiteSpace(steamRoot) || !string.IsNullOrWhiteSpace(home)
            || !string.IsNullOrWhiteSpace(dataHome);
        var steamOptions = new SteamDiscoveryOptions(Root: steamRoot, Home: home, XdgDataHome: dataHome,
            ProgramFiles: platform?.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        var install = services.Find<IReadOnlyList<StoreApp>>()?.FirstOrDefault(candidate =>
            candidate.Kind == "steam" && candidate.Id == DrgSteam.EnvironmentId);
        var environment = install is { InstallDirectory: { } directory, LibraryRoot: { } library }
            ? SteamEnvironment.FromInstall(new SteamApp(DrgSteam.AppId, install.Name, directory,
                library, install.BuildId, install.UpdatedAt, install.Installed,
                int.TryParse(install.Facts.GetValueOrDefault("stateFlags"), out var flags) ? flags : 0))
            : canDiscover ? SteamEnvironment.Discover([DrgSteam.AppId], steamOptions) : null;
        var discovery = environment is not null
            ? new SteamDiscoveryReport(
                environment.Root,
                environment.SearchedRoots,
                environment.Libraries.Select(library => library.Root).ToArray(),
                environment.DiscoveryDetail)
            : !canDiscover
                ? new SteamDiscoveryReport(
                    null,
                    [],
                    [],
                    "Steam root was not configured; set RELIB_STEAM_ROOT or RL_STEAM_ROOT.")
                : SteamEnvironment.Describe(steamOptions);
        var app = environment?.FindApp(DrgSteam.AppId);
        var layout = DrgLayout.Create(
            Path.Combine(paths.Data, "drg"),
            options.Setting("RL_DRG_DIR") ?? app?.InstallDirectory);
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
        var serviceRuntime = services.Find<IExtensionContractRuntime>();
        var integration = new DrgIntegrationSlot(serviceRuntime);
        services.Provide(integration);
        var codecSlot = new DrgCodecSlot(serviceRuntime);
        services.Provide(codecSlot);
        var codec = new DrgPakCodecClient(codecSlot);
        var integrator = new DrgIntegrator(
            layout,
            running,
            () => environment?.FindApp(DrgSteam.AppId)?.BuildId,
            build,
            integration,
            codec);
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
            codec,
            transfer,
            applyOverride: (profile, force, ct) =>
                deployment.ApplyProfileAsync(profile, force, progress: null, ct),
            uninstallOverride: (force, ct) => deployment.UninstallAsync(force, ct));
        var game = new DrgGame(layout, environment, discovery, profiles, integrator, running);
        var backups = new DrgBackupGame(layout, http, codec);
        var launch = new DrgLaunch(game, handoff, running);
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
        builder.AddShareGame(new DrgShareGame(layout, profiles, mods, integrator));
        builder.AddDoctorProbe(new DrgDoctorProbe(game));
        builder.AddPlugin(
            DrgProductPlugin.Id,
            new DrgProductPlugin(
                game, profiles, mods, integrator, launch, handoff, integration, deployment,
                services.Find<IGameLaunchGate>(), externalPlays, codecSlot, selectedFiles,
                Path.Combine(layout.CacheRoot, "staging")));
    }

    private sealed class DelegateProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
