using System.Reflection;
using Re.Abi;
using Re.Module.Sdk;
using Re.Platform;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Eco.HoYo;

/// <summary>The one product plugin for a HoYo game. It exports the shared operations and scans the
/// module assembly for declarative <c>[Command]</c> types, so a game that adds a command writes only
/// its attribute and a one-line adapter.</summary>
internal sealed class HoYoProductPlugin(
    HoYoOperations operations,
    Assembly commandAssembly) : IPlugin
{
    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IHoYoOperations>(_ => operations);
        builder.AddCommandsFromAssembly(commandAssembly, typeof(IHoYoOperations));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Builds the shared HoYo graph for one descriptor and registers it with the module host.
/// A thin game module supplies its descriptor and its own assembly; every service, capability and
/// plugin below the descriptor is identical between games.</summary>
public static class HoYoComposition
{
    /// <summary>The launcher-owned setting every HoYo family member may declare for the official
    /// HoYoPlay root.</summary>
    public const string LauncherDirectorySetting = "RL_HOYOPLAY_DIR";

    /// <summary>Registers the game contribution and the product plugin for one descriptor.</summary>
    /// <param name="game">The descriptor; every differing fact lives here.</param>
    /// <param name="builder">The module registration seam.</param>
    /// <param name="commandAssembly">The module assembly that declares the game's commands.</param>
    public static void Register(
        HoYoGameDescriptor game,
        IModuleConfiguration builder,
        Assembly commandAssembly)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(commandAssembly);
        game.Validate();

        var services = builder.Services;
        var http = services.Require<HttpClient>();
        var store = services.Require<IStore>();
        var environment = services.Require<IPlatformEnvironment>();
        var options = services.Require<ModuleOptions>();

        var platform = services.Find<IHoYoPlatform>()
            ?? new HoYoSystemPlatform(
                environment,
                services.Find<IProcessSessions>(),
                services.Find<IExternalHandoff>());
        var settings = new HoYoSettingsStore(store, game);
        var discovery = new HoYoDiscovery(
            game,
            platform,
            settings,
            options.Setting(game.GameDirectoryVariable),
            options.Setting(LauncherDirectorySetting));
        var versions = new HoYoVersionSource(http, game);
        var update = new HoYoClientUpdate(game, discovery, settings, versions);
        var verify = new HoYoClientVerify(game, discovery, platform);
        var launcher = new HoYoLauncherFinder(discovery, platform);
        var diagnostics = new HoYoDiagnostics(game, discovery, platform);
        var captures = new HoYoCaptureSource(game, discovery);
        var updateGate = services.Find<IGameUpdateGate>();
        var launchGate = services.Find<IGameLaunchGate>();
        var externalPlays = services.Find<IExternalPlaySessions>();

        var pluginId = new PluginId(game.PluginId);
        builder.AddGame(
            new HoYoGameStatus(
                game, discovery, update, verify, platform, diagnostics, captures),
            pluginId);
        builder.AddPlugin(
            pluginId,
            new HoYoProductPlugin(
                new HoYoOperations(
                    game, discovery, settings, launcher, platform, updateGate, launchGate,
                    externalPlays),
                commandAssembly));
    }
}
