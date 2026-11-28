using System.Net.Http;
using Re.Eco.Terraria;
using Re.Module.Sdk;
using Re.Platform.Local;
using Re.Product.Sharing;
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
            [TerrariaSteam.VanillaAppId, TerrariaSteam.TModLoaderAppId],
            new SteamDiscoveryOptions(Root: steamRoot));
        var discovery = environment is null
            ? SteamEnvironment.Describe(new SteamDiscoveryOptions(Root: steamRoot))
            : new SteamDiscoveryReport(
                environment.Root,
                environment.SearchedRoots,
                environment.Libraries.Select(library => library.Root).ToArray(),
                environment.DiscoveryDetail);
        var layout = TerrariaLayout.Discover();
        var steam = environment is null ? null : new SteamClient(environment);
        var catalog = new TerrariaModCatalog(
            http, Path.Combine(paths.Cache, "terraria"));
        var mods = new TerrariaMods(layout, environment, steam, catalog);
        var game = new TerrariaGame(layout, environment, steam, mods, discovery);

        if (services.Find<ShareGameRegistry>() is { } sharing
            && sharing.Find(TerrariaShareGame.GameIdentifier) is null)
        {
            sharing.Add(new TerrariaShareGame(mods));
        }

        builder.AddReadiness(new TerrariaReadiness(game));
        builder.AddDoctorProbe(new TerrariaDoctorProbe(game));
        builder.AddPlugin(
            TerrariaProductPlugin.Id,
            new TerrariaProductPlugin(game, mods, catalog, options.Progress));
    }
}
