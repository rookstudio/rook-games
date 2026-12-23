using System.Reflection;
using System.Runtime.ExceptionServices;
using Re.Abi;
using Re.Module.Sdk;
using Re.Platform;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Eco.HoYo;

/// <summary>The one product plugin for a HoYo game. It exports the shared operations and scans the
/// module assembly for declarative <c>[Command]</c> types whose route belongs to this descriptor,
/// so a game that adds a command writes only its attribute and a one-line adapter.</summary>
internal sealed class HoYoProductPlugin(
    HoYoOperations operations,
    string moduleId,
    Assembly commandAssembly) : IPlugin
{
    public void Configure(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (string.IsNullOrWhiteSpace(moduleId))
        {
            throw new InvalidOperationException(
                "The HoYo product plugin needs its descriptor module id.");
        }

        builder.Export<IHoYoOperations>(_ => operations);
        AddCommands(builder, commandAssembly, $"re.product/{moduleId}.");
    }

    /// <summary>Registers only the attributed commands in <paramref name="commandAssembly"/> that
    /// route under <paramref name="routePrefix"/> and take <see cref="IHoYoOperations"/> in their
    /// constructor. The generic <c>AddCommand&lt;TCommand, TIn, TOut&gt;</c> semantics and error
    /// behavior match the SDK's assembly registration extension.</summary>
    internal static int AddCommands(
        IPluginBuilder builder,
        Assembly commandAssembly,
        string routePrefix)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(commandAssembly);
        ArgumentNullException.ThrowIfNull(routePrefix);
        var add = typeof(IPluginBuilder).GetMethod(
                nameof(IPluginBuilder.AddCommand),
                BindingFlags.Instance | BindingFlags.Public)
            ?? throw new InvalidOperationException("IPluginBuilder.AddCommand was not found.");
        var count = 0;
        foreach (var type in commandAssembly.GetTypes()
                     .OrderBy(type => type.FullName, StringComparer.Ordinal))
        {
            if (type.IsAbstract
                || type.IsInterface
                || type.ContainsGenericParameters)
            {
                continue;
            }

            var attribute = type.GetCustomAttribute<CommandAttribute>();
            if (attribute is null
                || !attribute.Id.StartsWith(routePrefix, StringComparison.Ordinal))
            {
                continue;
            }

            if (!type.GetConstructors(
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Any(constructor => constructor.GetParameters()
                    .Any(parameter => parameter.ParameterType == typeof(IHoYoOperations))))
            {
                continue;
            }

            var contracts = type.GetInterfaces()
                .Where(candidate => candidate.IsGenericType
                    && candidate.GetGenericTypeDefinition() == typeof(ICommand<,>))
                .ToArray();
            if (contracts.Length != 1)
            {
                throw new InvalidOperationException(
                    $"{type.FullName} declares {contracts.Length} ICommand<,> contracts; "
                    + "a command must implement exactly one.");
            }

            var arguments = contracts[0].GetGenericArguments();
            try
            {
                add.MakeGenericMethod(type, arguments[0], arguments[1])
                    .Invoke(builder, parameters: null);
            }
            catch (TargetInvocationException exception) when (exception.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
                throw;
            }

            count++;
        }

        return count;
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
                game.ModuleId,
                commandAssembly));
    }
}
