using Re.Abi;
using Re.Accounts;
using Re.Application.Launching;
using Re.Application.Operations;
using Re.Eco.Hytale;
using Re.GameKit;
using Re.Module.Sdk;
using Re.Platform;
using Re.Platform.Local;
using Re.Product;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.Hytale;

/// <summary>Hytale's product module: official device-code and archive/mirror installation, the
/// official account provider, local and catalog content, managed Java, portable instances, saves,
/// diagnostics, worlds and a supervised offline or authenticated client launch. The module owns
/// installation and never delegates it to the official launcher or patches the client. The launcher
/// core never names the game; this module is discovered from the modules directory.</summary>
public sealed class HytaleModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "hytale";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new(
            "hytale",
            "Install, play online or offline and manage mirrors, instances, content and runtimes",
            31),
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
        var http = services.Require<HttpClient>();
        var launch = services.Find<LaunchWorkflow>();
        var processes = services.Find<IProcessQuery>();
        var playStats = services.Find<IPlayStats>();
        var launchOutputs = services.Find<ILaunchSessionOutputs>();
        var daemon = services.Find<DaemonGateway>();
        var launchGate = services.Find<IGameLaunchGate>();

        var discovery = new HytaleDiscovery(new HytaleDiscoveryOptions(
            Root: options.Setting("RL_HYTALE_ROOT"),
            GameDirectory: options.Setting("RL_HYTALE_GAME_DIR"),
            UserDataDirectory: options.Setting("RL_HYTALE_USER_DATA"),
            JavaExecutable: options.Setting("RL_HYTALE_JAVA")));
        var state = new HytaleState(store, Path.Combine(paths.Data, "hytale"));
        var game = new HytaleGame(
            state, discovery, javaProbe, processes: processes, stats: playStats);
        var installer = new HytaleInstaller(
            http,
            options.Setting("RL_HYTALE_ROOT") ?? HytaleLayout.OfficialRoot(),
            auth: new HytaleDownloaderAuth(http));
        var mirrors = new HytaleMirrors(store);

        var accounts = new HytaleAccounts(
            services.Find<IAccountDirectory>(),
            services.Find<IAccountSessionBroker>());
        // The official manifest and patch endpoints accept the same account access token the
        // launcher stores. Reading it here removes a needless device-code prompt when a Hytale
        // account is already selected, while the installer still falls back to that flow.
        installer.AccessToken = accounts.SelectedAccessTokenAsync;
        builder.AddAccountProvider(new HytaleAccountProvider(http));

        var catalog = new HytaleCatalogClient(
            http,
            options.Setting(HytaleCatalogClient.CurseForgeKeyVariable));
        var mods = new HytaleModsService(game, catalog);
        var content = new HytaleContentGame(game, mods, catalog);
        var updates = new HytaleContentUpdateGame(mods);
        var clientUpdate = new HytaleClientUpdate(game, installer, mirrors);
        var clientVerify = new HytaleClientVerify(game, installer, mirrors);
        var clientVersions = new HytaleClientVersions(game, installer, mirrors);
        var saves = new HytaleSaveGame(game);
        var diagnostics = new HytaleDiagnosticGame(game, launchOutputs);
        var runtime = new HytaleRuntimeProvisioner(
            game,
            http,
            Path.Combine(paths.Data, "hytale", "runtime"));
        var packages = new HytaleInstancePackage(game, installer);
        var share = new HytaleShareGame(game, mods);
        var captures = new HytaleCaptureSource(game);

        var ecosystem = new HytalePlugin(game, accounts: accounts, stats: playStats);

        builder.AddGame(new HytaleGameStatus(
            game: game,
            content: content,
            saves: saves,
            diagnostics: diagnostics,
            accounts: accounts,
            updates: updates,
            gameUpdate: clientUpdate,
            gameVerify: clientVerify,
            gameVersions: clientVersions,
            edits: content,
            captures: captures),
            HytaleProductPlugin.Id);
        builder.AddShareGame(share);
        builder.AddPlugin(HytalePlugin.Id, ecosystem);
        builder.AddPlugin(
            HytaleProductPlugin.Id,
            new HytaleProductPlugin(
                game,
                ecosystem.Launch,
                installer,
                mirrors,
                launch,
                options.MachineReadable,
                options.Progress,
                playStats,
                accounts,
                daemon,
                launchGate));
        builder.AddPlugin(
            HytaleCatalogPlugin.Id,
            new HytaleCatalogPlugin(
                game, catalog, options.MachineReadable, options.Progress));
        builder.AddPlugin(
            HytaleRuntimePlugin.Id,
            new HytaleRuntimePlugin(
                game,
                runtime,
                packages,
                installer,
                options.MachineReadable));
        builder.AddDoctorProbe(new HytaleDoctorProbe(game, accounts));
    }
}
