using Re.Eco.SS14;
using Re.Product;

namespace Re.Module.SS14;

/// <summary>The SS14 server source behind the platform's neutral <c>rl servers</c> command. It
/// reads the module's own hub/favorite cache and never starts a client or installs content.</summary>
internal sealed class SS14ServerBrowser(SS14Game game) : IServerBrowser
{
    public string GameId => SS14GameStatus.EcosystemId;

    public async Task<LauncherServerBrowserList> ListAsync(
        ServerBrowserQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var result = await game.ListServersAsync(
            new SS14ServerFilter
            {
                Search = query.Search,
                FavoritesOnly = query.FavoritesOnly,
                Limit = query.Limit,
            },
            refresh: false,
            offline: false,
            ct).ConfigureAwait(false);
        return new LauncherServerBrowserList(
            result.Servers.Select(ToView).ToArray(),
            result.Warnings.FirstOrDefault());
    }

    private static LauncherServerBrowserView ToView(SS14ServerView server) => new(
        server.Address,
        server.Name,
        server.Address,
        SS14GameStatus.EcosystemId,
        Players: server.Players,
        MaxPlayers: server.SoftMaxPlayers > 0 ? server.SoftMaxPlayers : null,
        Favorite: server.Favorite,
        Status: server.Source,
        Region: server.Region,
        Map: server.Map)
    {
        Facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["auth"] = server.AuthMode.ToString(),
            ["fork"] = server.ForkId ?? string.Empty,
            ["engine"] = server.EngineVersion ?? string.Empty,
            ["tags"] = string.Join(", ", server.Tags),
            ["whitelist"] = server.Whitelist ? "yes" : "no",
        },
    };
}
