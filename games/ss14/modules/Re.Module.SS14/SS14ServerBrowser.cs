using Re.Eco.SS14;
using Re.Product;

namespace Re.Module.SS14;

/// <summary>The SS14 server source behind the platform's neutral <c>rl servers</c> command. It
/// reads the module's own hub/favorite cache and never starts a client or installs content.
/// It also resolves a join request into the exact <c>rl ss14 play</c> command without starting
/// a process. Join refusals throw <see cref="InvalidOperationException"/> whose message begins
/// with one of <see cref="ServerBrowserErrorCodes"/> (also stored in <c>Data["code"]</c>), because
/// the contract does not define a dedicated refusal exception type.</summary>
internal sealed class SS14ServerBrowser(SS14Game game) : IServerBrowser, IServerBrowserJoin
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

    /// <inheritdoc />
    public async Task<LauncherServerJoin> ResolveJoinAsync(
        ServerBrowserJoinRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!string.Equals(request.GameId, SS14GameStatus.EcosystemId, StringComparison.Ordinal))
        {
            throw Refuse(
                ServerBrowserErrorCodes.JoinUnavailable,
                $"This browser joins '{SS14GameStatus.EcosystemId}' servers, not '{request.GameId}'.");
        }

        var serverId = string.IsNullOrWhiteSpace(request.ServerId) ? null : request.ServerId.Trim();
        var address = string.IsNullOrWhiteSpace(request.Address) ? null : request.Address.Trim();
        if (serverId is null && address is null)
        {
            throw Refuse(
                ServerBrowserErrorCodes.JoinUnknown,
                "A join request must name a server id or address.");
        }

        string? idAddress = null;
        if (serverId is not null)
        {
            if (!SS14Uris.TryParse(serverId, out var parsedId))
                throw Refuse(
                    ServerBrowserErrorCodes.JoinUnknown,
                    $"SS14 has no cached server with id '{serverId}'.");
            idAddress = parsedId.Value;
        }

        string? requestedAddress = null;
        if (address is not null)
        {
            if (!SS14Uris.TryParse(address, out var parsedAddress))
            {
                throw Refuse(
                    ServerBrowserErrorCodes.JoinRefused,
                    $"'{address}' is not an ss14:// or ss14s:// server address.");
            }
            requestedAddress = parsedAddress.Value;
        }

        if (idAddress is not null && requestedAddress is not null
            && !string.Equals(idAddress, requestedAddress, StringComparison.OrdinalIgnoreCase))
        {
            throw Refuse(
                ServerBrowserErrorCodes.JoinUnknown,
                $"Server id '{serverId}' does not name the requested address '{address}'.");
        }
        var target = requestedAddress ?? idAddress!;
        var known = await CachedServersAsync(ct).ConfigureAwait(false);
        if (!known.TryGetValue(target, out var displayName))
        {
            throw Refuse(
                ServerBrowserErrorCodes.JoinUnknown,
                $"SS14 has no cached hub, favorite or history server for '{target}'.");
        }

        var arguments = new List<string> { target };
        if (request.AcceptPolicy)
            arguments.Add("--accept-policy");
        if (request.AllowDownload)
            arguments.Add("--allow-download");
        if (request.Confirmed)
            arguments.Add("--allow-launch");
        var name = string.IsNullOrWhiteSpace(displayName) ? target : displayName!;
        return new LauncherServerJoin(
            SS14GameStatus.EcosystemId,
            serverId ?? target,
            SS14Kinds.Server,
            target,
            new LauncherNextCommand("ss14 play", arguments),
            $"Join {name} at {target}.");
    }

    private async Task<Dictionary<string, string?>> CachedServersAsync(CancellationToken ct)
    {
        var known = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        foreach (var favorite in document.Favorites)
            Add(known, favorite.Address, favorite.Name);
        foreach (var entry in document.History)
            Add(known, entry.Address, entry.Name);
        foreach (var hub in await game.HubListAsync(ct).ConfigureAwait(false))
        {
            var snapshot = await game.Hubs.ReadCachedAsync(hub, ct).ConfigureAwait(false);
            if (snapshot is null)
                continue;
            foreach (var entry in snapshot.Servers)
            {
                if (!string.IsNullOrWhiteSpace(entry.Address))
                    Add(known, entry.Address!, entry.Status?.Name);
            }
        }
        return known;
    }

    private static void Add(
        Dictionary<string, string?> known,
        string address,
        string? name)
    {
        if (!SS14Uris.TryParse(address, out var parsed))
            return;
        var canonical = parsed.Value;
        if (!known.TryGetValue(canonical, out var existing)
            || string.IsNullOrWhiteSpace(existing))
        {
            known[canonical] = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        }
    }

    private static InvalidOperationException Refuse(string code, string message)
    {
        var exception = new InvalidOperationException($"{code}: {message}");
        exception.Data["code"] = code;
        return exception;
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
        CanJoin = true,
    };
}
