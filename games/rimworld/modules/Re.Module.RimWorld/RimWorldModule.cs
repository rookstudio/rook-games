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
        var kernel = services.Require<KernelWorkspace>();
        var processes = services.Find<IProcessQuery>();

        var steamRoot = options.Setting("RELIB_STEAM_ROOT")
            ?? options.Setting("RL_STEAM_ROOT");
        var steam = SteamEnvironment.Discover(
            [RimWorldDiscovery.SteamAppId],
            new SteamDiscoveryOptions(Root: steamRoot));
        var steamClient = steam is null ? null : new Re.Steam.SteamClient(steam);
        var workshopCatalog = new RimWorldWorkshopCatalog(services.Find<HttpClient>());
        var workspace = new RimWorldWorkspace(
            paths.Data,
            options.Setting("RL_RIMWORLD_DIR"),
            options.Setting("RL_RIMWORLD_CONFIG"),
            steam,
            processes: processes,
            steamClient: steamClient,
            workshopCatalog: workshopCatalog);

        // One storage declaration serves the workspace's plans and the platform's own surfaces; the
        // journal is the only thing that may act on it, and it is bound before any command runs.
        var storage = new RimWorldStorage(workspace);
        workspace.Bind(new RimWorldKernelJournal(storage, kernel));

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
