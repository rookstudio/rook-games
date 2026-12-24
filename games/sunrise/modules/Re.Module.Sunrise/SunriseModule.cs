using System.Net.Http;
using Re.Abi;
using Re.Accounts;
using Re.Application.Launching;
using Re.Module.Sunrise;
using Re.Eco.Sunrise;
using Re.GameKit;
using Re.Module.Sdk;
using Re.Platform;
using Re.Platform.Local;
using Re.Product;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.Sunrise;

/// <summary>Sunrise's product module: direct download, resource preparation, local instances and
/// consented Play. The launcher core never references the game; this module is discovered from the
/// modules directory and can be installed without Minecraft.</summary>
public sealed class SunriseModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "sunrise";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("sunrise", "Unofficial Sunrise builds: install, prepare and play (needs a Microsoft account that owns Minecraft: Java Edition)", 25),
    ];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        PayloadMetadata.Register(SunrisePayloadJsonContext.Default);
        var services = builder.Services;
        var paths = services.Require<ProductPaths>();
        var http = services.Require<HttpClient>();
        var environment = services.Require<IPlatformEnvironment>();
        var javaProbe = services.Require<IJavaRuntimeProbe>();
        var launch = services.Require<ILaunchWorkflow>();
        var options = services.Require<ModuleOptions>();
        var accounts = services.Require<IAccountDirectory>();
        var accountSessions = services.Require<IAccountSessionBroker>();
        var playStats = services.Find<IPlayStats>();

        var moduleCache = Path.Combine(paths.Cache, "sunrise");
        var layout = new SunriseLayout(
            Path.Combine(paths.Data, "sunrise"),
            Path.Combine(moduleCache, "cache"),
            Path.Combine(moduleCache, "runtime"));
        IStore? activeStore = null;
        var state = new SunriseState(
            () => activeStore ?? throw new InvalidOperationException(
                "Sunrise instance state is only available after the Sunrise plugin activates."),
            layout,
            services.Find<IImportStaging>());
        var installer = new SunriseInstaller(layout, http);
        var preparation = new SunrisePreparation(
            layout, http, environment, javaProbe, services.Find<IProcessSessions>());
        var launcher = new SunriseLocalLauncher(layout, state, installer);
        var sessions = new SunrisePlatformSessions(
            accounts,
            accountSessions,
            services.Find<IAccountSessionFileProjection>());
        var content = new SunriseContentGame(state);

        builder.AddGame(new SunriseGameStatus(
            launcher,
            sessions,
            new SunriseBackupGame(layout),
            state,
            content,
            content,
            new SunriseSaveGame(state),
            new SunriseDiagnosticGame(state),
            new SunriseCaptureSource(state),
            accounts,
            accountSessions,
            playStats),
            SunriseProductPlugin.Id);
        builder.AddPlugin(
            SunrisePlugin.Id,
            new SunrisePlugin(
                launcher,
                new SunriseGameLocator(layout.Root, layout.GameHome),
                sessions,
                store => activeStore = store));
        var surfaceRegistry = builder.Services.Find<IModuleSurfaceRegistry>();
        if (surfaceRegistry is not null)
            surfaceRegistry.Register(new SunriseSurfaceProvider(launcher, state));
        builder.AddPlugin(
            SunriseProductPlugin.Id,
            new SunriseProductPlugin(
                launcher,
                launch,
                sessions,
                installer,
                preparation,
                state,
                options.Progress,
                store => activeStore = store,
                playStats,
                services.Find<IGameLaunchGate>()));
    }
}
