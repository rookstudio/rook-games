using System.Net.Http;
using Re.Eco.Valheim;
using Re.Module.Sdk;
using Re.Platform.Local;
using Re.Product.Sharing;
using Re.Steam;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.Valheim;

/// <summary>Valheim's Steam-backed module. It owns native launch, the BepInEx loader and
/// Thunderstore packages; the platform core and the GUI do not name the game.</summary>
public sealed class ValheimModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "valheim";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("valheim", "Install, launch and mod Valheim", 26),
    ];

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var http = services.Require<HttpClient>();
        var paths = services.Require<ProductPaths>();
        var options = services.Require<ModuleOptions>();

        var steamRoot = options.Setting("RELIB_STEAM_ROOT")
            ?? options.Setting("RL_STEAM_ROOT");
        var environment = SteamEnvironment.Discover(
            [ValheimSteam.AppId],
            new SteamDiscoveryOptions(Root: steamRoot));
        var discovery = environment is null
            ? SteamEnvironment.Describe(new SteamDiscoveryOptions(Root: steamRoot))
            : new SteamDiscoveryReport(
                environment.Root,
                environment.SearchedRoots,
                environment.Libraries.Select(library => library.Root).ToArray(),
                environment.DiscoveryDetail);
        var app = environment?.FindApp(ValheimSteam.AppId);
        var layout = ValheimLayout.Create(
            Path.Combine(paths.Data, "valheim"), app?.InstallDirectory);
        var loader = new BepInExLoader(layout);
        var profiles = new ValheimProfiles(layout, loader);
        var client = new ThunderstoreClient(http);
        var mods = new ValheimMods(layout, client, loader, profiles);
        var game = new ValheimGame(layout, environment, discovery, loader, profiles);
        var launcher = new ValheimLauncher(
            game, environment is null ? null : new SteamClient(environment));

        if (services.Find<ShareGameRegistry>() is { } sharing
            && sharing.Find(ValheimShareGame.GameIdentifier) is null)
        {
            sharing.Add(new ValheimShareGame(profiles, mods, layout, loader));
        }

        builder.AddReadiness(new ValheimReadiness(game));
        builder.AddPlugin(
            ValheimProductPlugin.Id,
            new ValheimProductPlugin(
                game, loader, mods, profiles, launcher, client, options.Progress));
    }
}
