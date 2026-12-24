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

/// <summary>Hytale's product module: official device-code and archive/mirror installation, local
/// and catalog content, managed Java, portable instances, saves, diagnostics, worlds and a
/// supervised offline or authenticated client launch. Official sign-in lives in the host-trusted
/// <c>accounts.hytale</c> account-provider package component. The module owns installation and
/// never delegates it to the official launcher or patches the client. The launcher core never
/// names the game; this module is discovered from the modules directory.</summary>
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
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        PayloadMetadata.Register(HytalePayloadJsonContext.Default);
        var services = builder.Services;
        var paths = services.Require<ProductPaths>();
        var options = services.Require<ModuleOptions>();
        var store = services.Require<IStore>();
        var javaProbe = services.Require<IJavaRuntimeProbe>();
        var http = services.Require<HttpClient>();
        var launch = services.Find<ILaunchWorkflow>();
        var accountLaunch = services.Find<IAccountLaunchWorkflow>();
        var processes = services.Find<IProcessQuery>();
        var processSessions = services.Find<IProcessSessions>();
        var selectedFiles = services.Find<ISelectedFileAccess>();
        var platformEnvironment = services.Find<IPlatformEnvironment>();
        var platformPaths = services.Find<IPlatformPaths>();
        var playStats = services.Find<IPlayStats>();
        var launchOutputs = services.Find<ILaunchSessionOutputs>();
        var launchGate = services.Find<IGameLaunchGate>();
        var isGuest = string.Equals(
            builder.GetType().FullName,
            "Re.Sandbox.Guest.GuestModuleConfiguration",
            StringComparison.Ordinal);

        var officialRoot = options.Setting("RL_HYTALE_ROOT")
            ?? Path.Combine(paths.Data, "hytale", "official");
        var discovery = new HytaleDiscovery(new HytaleDiscoveryOptions(
            Root: officialRoot,
            GameDirectory: options.Setting("RL_HYTALE_GAME_DIR"),
            UserDataDirectory: options.Setting("RL_HYTALE_USER_DATA"),
            JavaExecutable: options.Setting("RL_HYTALE_JAVA"),
            Environment: platformEnvironment));
        var state = new HytaleState(store, Path.Combine(paths.Data, "hytale"));
        var game = new HytaleGame(
            state,
            discovery,
            javaProbe,
            processes: processes,
            stats: playStats,
            environment: platformEnvironment);
        var installer = new HytaleInstaller(
            http,
            officialRoot,
            auth: new HytaleDownloaderAuth(http),
            processSessions: processSessions);
        var mirrors = new HytaleMirrors(store);

        var accounts = new HytaleAccounts(
            services.Find<IAccountDirectory>(),
            services.Find<IAccountSessionBroker>());
        // Secret settings are withheld from guest configuration. In the guest the host injects
        // the CurseForge x-api-key header through the declared HTTP credential grant instead.
        var catalog = new HytaleCatalogClient(
            http,
            isGuest ? null : options.Setting(HytaleCatalogClient.CurseForgeKeyVariable),
            curseForgeHostAuth: isGuest);
        var mods = new HytaleModsService(game, catalog);
        var content = new HytaleContentGame(game, mods, catalog);
        var updates = new HytaleContentUpdateGame(mods);
        var clientUpdate = new HytaleClientUpdate(game, installer, mirrors);
        var clientVerify = new HytaleClientVerify(game, installer, mirrors);
        var clientVersions = new HytaleClientVersions(game, installer, mirrors);
        var saves = new HytaleSaveGame(game);
        var diagnostics = new HytaleDiagnosticGame(game, launchOutputs);
        var staging = Path.Combine(paths.Cache, "hytale", "staging");
        var runtime = new HytaleRuntimeProvisioner(
            game,
            http,
            Path.Combine(paths.Data, "hytale", "runtime"));
        var packages = new HytaleInstancePackage(
            game, installer, selectedFiles, staging);
        var share = new HytaleShareGame(game, mods);
        var pictures = platformEnvironment?.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (string.IsNullOrWhiteSpace(pictures) && platformPaths is not null)
            pictures = Path.Combine(platformPaths.Home, "Pictures");
        var captures = new HytaleCaptureSource(game, pictures);

        var ecosystem = new HytalePlugin(
            game, accounts: accounts, stats: playStats, environment: platformEnvironment);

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
        var surfaceRegistry = builder.Services.Find<IModuleSurfaceRegistry>();
        if (surfaceRegistry is not null)
            surfaceRegistry.Register(new HytaleSurfaceProvider(game));
        builder.AddPlugin(
            HytaleProductPlugin.Id,
            new HytaleProductPlugin(
                game,
                installer,
                mirrors,
                launch,
                options.MachineReadable,
                options.Progress,
                playStats,
                accounts,
                launchGate,
                accountLaunch,
                selectedFiles,
                staging));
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
