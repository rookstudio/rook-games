using System.Net.Http;
using Re.Abi;
using Re.Application.Reconciliation;
using Re.Eco.Terraria;
using Re.GameKit;
using Re.Module.Sdk;
using Re.Platform.Local;
using Re.Product.Sharing;
using Re.Platform;
using Re.Product;
using Re.Steam;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.Terraria;

/// <summary>Terraria's Steam-backed module. It owns vanilla Terraria, tModLoader and tModLoader's
/// Workshop mods; the platform core and the GUI do not name the game. Steam is the only supported
/// distribution, so there is no standalone install or launch fallback.</summary>
public sealed class TerrariaModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "terraria";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("terraria", "Set up, launch and mod Terraria through Steam", 22),
    ];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        PayloadMetadata.Register(TerrariaPayloadJsonContext.Default);
        var services = builder.Services;
        var http = services.Require<HttpClient>();
        var paths = services.Require<ProductPaths>();
        var options = services.Require<ModuleOptions>();
        var store = services.Require<IStore>();
        var reconciliation = services.Require<IReconciliationWorkflow>();
        var processes = services.Find<IProcessQuery>();
        var externalPlays = services.Find<IExternalPlaySessions>();
        var launchGate = services.Find<IGameLaunchGate>();
        var handoff = services.Find<IExternalHandoff>();
        var selectedFiles = services.Find<ISelectedFileAccess>();

        var steamRoot = options.Setting("RELIB_STEAM_ROOT")
            ?? options.Setting("RL_STEAM_ROOT");
        var platform = services.Find<IPlatformEnvironment>();
        var discoveryOptions = new SteamDiscoveryOptions(Root: steamRoot,
            Home: platform?.GetEnvironmentVariable("HOME") ?? platform?.GetEnvironmentVariable("USERPROFILE"),
            XdgDataHome: platform?.GetEnvironmentVariable("XDG_DATA_HOME"),
            ProgramFiles: platform?.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        var environment = SteamEnvironment.Discover(
            [TerrariaSteam.VanillaAppId, TerrariaSteam.TModLoaderAppId],
            discoveryOptions);
        var discovery = environment is null
            ? SteamEnvironment.Describe(discoveryOptions)
            : new SteamDiscoveryReport(
                environment.Root,
                environment.SearchedRoots,
                environment.Libraries.Select(library => library.Root).ToArray(),
                environment.DiscoveryDetail);
        var betaKey = environment?.FindApp(TerrariaSteam.TModLoaderAppId)?.BetaKey;
        var dataRoot = options.Setting("RL_TERRARIA_DATA");
        var layout = services.Find<TerrariaLayout>()
            ?? (string.IsNullOrWhiteSpace(dataRoot)
                ? TerrariaLayout.Discover(betaKey: betaKey)
                : TerrariaLayout.FromDataRoot(dataRoot, betaKey));
        var catalog = new TerrariaModCatalog(
            http, Path.Combine(paths.Cache, "terraria"));
        var plugin = new TerrariaPlugin(layout, store);
        var mods = new TerrariaMods(
            layout,
            environment,
            handoff,
            catalog,
            apply: new KernelModFileApply(reconciliation, plugin.ModSet),
            processes: processes);
        var game = new TerrariaGame(
            layout, environment, handoff, mods, discovery, processes: processes);
        var content = new TerrariaContentGame(game, mods, catalog);

        var netplay = services.Find<NetplayGameRegistry>();
        if (netplay is not null)
        {
            var registered = netplay.Find(TerrariaNetplayGame.Id);
            if (registered is null)
            {
                var netplayRegistration = netplay.RegisterWithOwner(new TerrariaNetplayGame(
                    game.StatusAsync,
                    async (edition, arguments, ct) =>
                    {
                        if (launchGate is not null)
                        {
                            var gate = await TerrariaLaunchGate
                                .PrepareAsync(launchGate, TerrariaNetplayGame.PlayNext, ct)
                                .ConfigureAwait(false);
                            if (gate.Failure is { } failure)
                            {
                                return TerrariaActionResult.Refuse(
                                    edition, "play", failure.Message, failure.Next);
                            }
                        }
                        var result = await game.LaunchAsync(
                            edition, allowLaunch: true, arguments, ct).ConfigureAwait(false);
                        await TerrariaExternalPlays.RecordAsync(
                            game, externalPlays, edition, result, ct).ConfigureAwait(false);
                        return result;
                    }));
                builder.Attach(TerrariaProductPlugin.Id, netplayRegistration);
            }
            else if (!string.Equals(
                         registered.GetType().FullName,
                         typeof(TerrariaNetplayGame).FullName,
                         StringComparison.Ordinal))
            {
                // Conformance re-runs Register against the live services; a staged module also
                // observes the installed adapter as a same-named type from its own load context.
                throw new InvalidOperationException(
                    $"A different netplay adapter already claims game '{TerrariaNetplayGame.Id}'.");
            }
        }

        builder.AddPlugin(TerrariaPlugin.Id, plugin);
        builder.AddShareGame(new TerrariaShareGame(mods, processes));

        builder.AddGame(new TerrariaGameStatus(
            game,
            content,
            new TerrariaContentUpdateGame(mods),
            new TerrariaSaveGame(game),
            new TerrariaDiagnosticGame(environment),
            new TerrariaCaptureSource(game)),
            TerrariaProductPlugin.Id);
        builder.AddDoctorProbe(new TerrariaDoctorProbe(game));
        builder.AddPlugin(
            TerrariaProductPlugin.Id,
            new TerrariaProductPlugin(
                game,
                mods,
                catalog,
                options.Progress,
                externalPlays,
                launchGate,
                selectedFiles,
                Path.Combine(paths.Cache, "terraria", "selected")));
    }
}
