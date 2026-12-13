using Re.Eco.Terraria;
using Re.Product;

namespace Re.Module.Terraria;

/// <summary>Terraria's save capability over the tModLoader save root. Worlds and players are
/// separate roots; the config root is the tModLoader folder itself, with the subtrees another root
/// or the content surface already owns excluded. The platform owns capture, restore and retention;
/// this adapter only states the verified boundary.</summary>
internal sealed class TerrariaSaveGame(TerrariaGame game) : ISaveGame
{
    private static readonly SaveExclusion[] ConfigExclusions =
    [
        new("config", "Worlds", "captured by the worlds root"),
        new("config", "Players", "captured by the players root"),
        new("config", "Mods", "installed mods and enabled.json are content, not save data"),
        new("config", "Logs", "generated log output"),
        new("config", "Cache", "generated cache rebuilt on demand"),
    ];

    /// <inheritdoc />
    public string GameId => TerrariaGameStatus.EcosystemId;

    /// <inheritdoc />
    public Task<IReadOnlyList<SaveSet>> ListAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<SaveSet>>([Describe()]);
    }

    /// <inheritdoc />
    public Task<SaveSet?> GetAsync(string instanceId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(
            string.Equals(instanceId, ContentInstanceIds.Single, StringComparison.Ordinal)
                ? Describe()
                : null);
    }

    private SaveSet Describe()
    {
        var layout = game.Layout;
        var tmodLoaderRoot = Path.GetFullPath(layout.TModLoaderRoot);
        return new SaveSet(
            GameId,
            ContentInstanceIds.Single,
            "tModLoader",
            game.InstalledTModLoaderVersion,
            [
                new SaveRoot("worlds", Path.GetFullPath(layout.Worlds), "Worlds"),
                new SaveRoot("players", Path.GetFullPath(layout.Players), "Players"),
                new SaveRoot("config", tmodLoaderRoot, "Configuration"),
            ])
        {
            Excluded = ConfigExclusions,
            Facts = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["dataRoot"] = Path.GetFullPath(layout.DataRoot),
                ["tModLoaderRoot"] = tmodLoaderRoot,
                ["enabledList"] = Path.GetFullPath(layout.EnabledFile),
            },
        };
    }
}
