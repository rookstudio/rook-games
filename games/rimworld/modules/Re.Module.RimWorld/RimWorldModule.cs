using Re.Application.Launching;
using Re.Eco.RimWorld;
using Re.GameKit;
using Re.Platform;
using Re.Kernel;
using Re.Module.Sdk;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Sharing;
using Re.Steam;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.RimWorld;

/// <summary>RimWorld's module. It owns a GOG/direct install just as well as a Steam one: discovery
/// first honours an explicit override, then deployment settings, then known local paths, and only
/// last a Steam library that already contains app 294100. No install command downloads the game;
/// the module manages mods, load order, profiles and a direct native launch, and every write it
/// makes is planned as kernel steps under the config and launcher-data roots the ecosystem declares.</summary>
public sealed class RimWorldModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "rimworld";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("rimworld", "Set up, mod and launch RimWorld", 24),
    ];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        PayloadMetadata.Register(RimWorldPayloadJsonContext.Default);
        var services = builder.Services;
        var paths = services.Require<ProductPaths>();
        var options = services.Require<ModuleOptions>();
        var platformPaths = services.Find<IPlatformPaths>();
        var processes = services.Find<IProcessQuery>();
        var handoff = services.Find<IExternalHandoff>();
        var selectedFiles = services.Find<ISelectedFileAccess>();
        var importStaging = services.Find<IImportStaging>();

        // A sandboxed guest can read only the roots its grants declare. Steam discovery therefore
        // runs only from the explicit relib/rl steam-root settings instead of ambient home paths.
        var steamRoot = options.Setting("RELIB_STEAM_ROOT");
        if (string.IsNullOrWhiteSpace(steamRoot))
            steamRoot = options.Setting("RL_STEAM_ROOT");
        var steam = string.IsNullOrWhiteSpace(steamRoot)
            ? null
            : SteamEnvironment.Discover(
                [RimWorldDiscovery.SteamAppId],
                new SteamDiscoveryOptions(Root: steamRoot));
        var workshopCatalog = new RimWorldWorkshopCatalog(services.Find<HttpClient>());
        string? home = string.IsNullOrWhiteSpace(platformPaths?.Home)
            ? null
            : platformPaths!.Home;
        string? configHome = string.IsNullOrWhiteSpace(platformPaths?.ConfigHome)
            ? null
            : platformPaths!.ConfigHome;
        var workspace = new RimWorldWorkspace(
            paths.Data,
            environmentGameDir: options.Setting("RL_RIMWORLD_DIR"),
            environmentConfigDir: options.Setting("RL_RIMWORLD_CONFIG"),
            steam: steam,
            isGameRunning: processes is null
                ? static () => false
                : () => ProcessProbe.IsRunning(processes, RimWorldProcess.Names),
            home: home,
            xdgConfigHome: configHome,
            externalHandoff: handoff,
            workshopCatalog: workshopCatalog,
            cacheRoot: Path.Combine(Path.GetFullPath(paths.Cache), "rimworld"),
            selectedFiles: selectedFiles,
            importStaging: importStaging);

        // One storage declaration serves the workspace's plans and the platform's own surfaces; the
        // journal is the only thing that may act on it, and it is bound before any command runs.
        // The kernel workspace lives inside the module's own state root so a guest worker never
        // writes the host kernel workspace.
        var storage = new RimWorldStorage(workspace);
        workspace.Bind(new RimWorldKernelJournal(
            storage, new KernelWorkspace(Path.Combine(workspace.DataRoot, "kernel"))));

        builder.AddGame(new RimWorldGameStatus(
            workspace,
            new RimWorldContentGame(workspace),
            new RimWorldContentUpdateGame(workspace),
            new RimWorldDiagnostics(workspace)),
            RimWorldProductPlugin.Id);
        builder.AddPlugin(
            RimWorldProductPlugin.Id,
            new RimWorldProductPlugin(
                workspace,
                storage,
                new RimWorldPlan(workspace),
                new RimWorldLaunch(workspace),
                services.Find<ILaunchWorkflow>(),
                workshopCatalog,
                services.Find<IGameLaunchGate>()));
        builder.AddContentSortProvider(new RimWorldSortProvider(workspace));
        builder.AddShareGame(new RimWorldShareGame(workspace));
        builder.AddDoctorProbe(new RimWorldDoctorProbe(workspace));
    }
}
