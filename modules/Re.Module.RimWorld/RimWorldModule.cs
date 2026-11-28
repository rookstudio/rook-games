using Re.Eco.RimWorld;
using Re.Module.Sdk;
using Re.Platform.Local;
using Re.Product.Sharing;
using Re.Steam;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.RimWorld;

/// <summary>RimWorld's module. It owns a GOG/direct install just as well as a Steam one: discovery
/// first honours an explicit override, then deployment settings, then known local paths, and only
/// last a Steam library that already contains app 294100. No install command downloads the game;
/// the module manages mods, load order, profiles and a direct native launch.</summary>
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
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var paths = services.Require<ProductPaths>();
        var options = services.Require<ModuleOptions>();

        var steamRoot = options.Setting("RELIB_STEAM_ROOT")
            ?? options.Setting("RL_STEAM_ROOT");
        var steam = SteamEnvironment.Discover(
            [RimWorldDiscovery.SteamAppId],
            new SteamDiscoveryOptions(Root: steamRoot));
        var workspace = new RimWorldWorkspace(
            paths.Data,
            options.Setting("RL_RIMWORLD_DIR"),
            options.Setting("RL_RIMWORLD_CONFIG"),
            steam);

        builder.AddReadiness(new RimWorldReadiness(workspace));
        builder.AddPlugin(
            RimWorldProductPlugin.Id,
            new RimWorldProductPlugin(workspace));
        if (services.Find<ShareGameRegistry>() is { } sharing
            && sharing.Find(RimWorldShareGame.GameIdentifier) is null)
        {
            sharing.Add(new RimWorldShareGame(workspace));
        }
    }
}
