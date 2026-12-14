using System.Globalization;
using Re.Abi;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Servers;
using Re.Kernel;
using Re.Product;

namespace Re.Module.Minecraft;

/// <summary>The Minecraft server source behind the platform's neutral <c>rl servers</c> command. It
/// reads each instance's own <c>servers.dat</c> through the same parser the editor uses and never
/// starts a process, installs content or contacts an address. A row is the saved entry: the source
/// carries no players, latency or favorite flag, so those fields stay empty instead of guessed. It
/// also resolves a saved row into the exact <c>rl minecraft instance launch</c> command for a
/// per-launch join override.</summary>
internal sealed class MinecraftServerBrowser(
    Func<IStore> store,
    KernelWorkspace workspace) : IServerBrowser, IServerBrowserJoin
{
    private const int MaxRows = 500;

    /// <inheritdoc />
    public string GameId => MinecraftPlugin.EcosystemId;

    /// <inheritdoc />
    public async Task<LauncherServerBrowserList> ListAsync(
        ServerBrowserQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var rows = new List<LauncherServerBrowserView>();
        string? warning = null;
        foreach (var (instance, servers) in await ReadRowsAsync(ct, error => warning ??= error)
                     .ConfigureAwait(false))
        {
            foreach (var server in servers)
                rows.Add(View(instance, server));
        }

        var search = query.Search?.Trim();
        IEnumerable<LauncherServerBrowserView> selected = rows;
        if (search is { Length: > 0 })
        {
            selected = selected.Where(row =>
                row.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                || row.Address.Contains(search, StringComparison.OrdinalIgnoreCase));
        }
        if (query.FavoritesOnly)
        {
            // servers.dat has no favorite flag; reporting every saved row as a favorite would
            // invent a preference the file does not carry.
            selected = [];
        }

        var limit = query.Limit <= 0 ? 0 : Math.Min(query.Limit, MaxRows);
        var ordered = selected
            .OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Address, StringComparer.Ordinal)
            .ThenBy(row => row.Facts.GetValueOrDefault("instance"), StringComparer.Ordinal)
            .Take(limit)
            .ToArray();
        return new LauncherServerBrowserList(ordered, warning);
    }

    /// <inheritdoc />
    public async Task<LauncherServerJoin> ResolveJoinAsync(
        ServerBrowserJoinRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!string.Equals(request.GameId, MinecraftPlugin.EcosystemId, StringComparison.Ordinal))
        {
            throw Refuse(
                ServerBrowserErrorCodes.JoinUnavailable,
                $"This browser joins '{MinecraftPlugin.EcosystemId}' servers, not '{request.GameId}'.");
        }

        var serverId = string.IsNullOrWhiteSpace(request.ServerId) ? null : request.ServerId.Trim();
        var address = string.IsNullOrWhiteSpace(request.Address) ? null : request.Address.Trim();
        if (serverId is null && address is null)
        {
            throw Refuse(
                ServerBrowserErrorCodes.JoinUnknown,
                "A Minecraft join request must name a saved server id or address.");
        }

        MinecraftServerAddress? requestedAddress = null;
        if (address is not null)
        {
            try
            {
                requestedAddress = MinecraftServers.ParseAddress(address);
            }
            catch (MinecraftServerException exception)
            {
                throw Refuse(ServerBrowserErrorCodes.JoinRefused, exception.Message);
            }
        }

        var saved = new List<(MinecraftInstance Instance, MinecraftServer Server, string RowId)>();
        foreach (var (instance, servers) in await ReadRowsAsync(ct, _ => { }).ConfigureAwait(false))
        {
            foreach (var server in servers)
                saved.Add((instance, server, $"{instance.Id}:{server.Name}"));
        }

        (MinecraftInstance Instance, MinecraftServer Server, string RowId) match;
        if (serverId is not null
            && saved.Where(row => string.Equals(
                    row.RowId, serverId, StringComparison.OrdinalIgnoreCase))
                .ToArray() is { Length: > 0 } byId)
        {
            if (byId.Length > 1)
            {
                throw Refuse(
                    ServerBrowserErrorCodes.JoinUnknown,
                    $"Server id '{serverId}' names more than one saved Minecraft server.");
            }
            match = byId[0];
        }
        else
        {
            // A server id that is not a listed row id may still be a saved address; a caller that
            // named the row id and an address asks for one consistent target.
            var lookup = requestedAddress;
            if (serverId is not null)
            {
                MinecraftServerAddress? fromId;
                try
                {
                    fromId = MinecraftServers.ParseAddress(serverId);
                }
                catch (MinecraftServerException)
                {
                    throw Refuse(
                        ServerBrowserErrorCodes.JoinUnknown,
                        $"Minecraft has no saved server with id '{serverId}'.");
                }
                if (lookup is not null
                    && !string.Equals(
                        lookup.Format(), fromId.Format(), StringComparison.OrdinalIgnoreCase))
                {
                    throw Refuse(
                        ServerBrowserErrorCodes.JoinUnknown,
                        $"Server id '{serverId}' does not name the requested address '{address}'.");
                }
                lookup = fromId;
            }
            if (lookup is null)
            {
                throw Refuse(
                    ServerBrowserErrorCodes.JoinUnknown,
                    "A Minecraft join request must name a saved server id or address.");
            }
            var byAddress = saved
                .Where(row => MatchesAddress(row.Server, lookup))
                .ToArray();
            if (byAddress.Length == 0)
            {
                throw Refuse(
                    ServerBrowserErrorCodes.JoinUnknown,
                    $"Minecraft has no saved server for '{serverId ?? address}'.");
            }
            if (byAddress.Length > 1)
            {
                throw Refuse(
                    ServerBrowserErrorCodes.JoinUnknown,
                    $"'{address ?? serverId}' matches {byAddress.Length} saved Minecraft servers; "
                    + "name the row id listed by 'rl servers'.");
            }
            match = byAddress[0];
        }

        MinecraftServerAddress parsed;
        try
        {
            parsed = MinecraftServers.ParseAddress(match.Server.Address);
        }
        catch (MinecraftServerException exception)
        {
            throw Refuse(ServerBrowserErrorCodes.JoinRefused, exception.Message);
        }

        if (address is not null
            && requestedAddress is not null
            && !string.Equals(
                parsed.Format(), requestedAddress.Format(), StringComparison.OrdinalIgnoreCase))
        {
            throw Refuse(
                ServerBrowserErrorCodes.JoinUnknown,
                $"Server '{match.RowId}' names '{match.Server.Address}', not "
                + $"'{requestedAddress.Format()}'.");
        }

        var command = new LauncherNextCommand(
            "minecraft instance launch",
            [
                match.Instance.Id,
                "--server",
                parsed.Host,
                "--port",
                parsed.Port.ToString(CultureInfo.InvariantCulture),
                "--allow-launch",
            ]);
        return new LauncherServerJoin(
            MinecraftPlugin.EcosystemId,
            match.RowId,
            MinecraftPlugin.Kind,
            match.Instance.Id,
            command,
            $"Join {match.Server.Name} at {parsed.Format()} from instance '{match.Instance.Id}'.");
    }

    private async Task<IReadOnlyList<(MinecraftInstance Instance, IReadOnlyList<MinecraftServer> Servers)>>
        ReadRowsAsync(CancellationToken ct, Action<string> onError)
    {
        var instances = await new MinecraftInstanceRegistry(store())
            .ListAsync(ct)
            .ConfigureAwait(false);
        var rows = new List<(MinecraftInstance, IReadOnlyList<MinecraftServer>)>();
        foreach (var instance in instances)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                rows.Add((instance, MinecraftServers.List(Root(instance))));
            }
            catch (MinecraftServerException exception)
            {
                // One unreadable list must not hide every other instance's entries. The platform
                // renders the first advisory; the skipped list keeps its file untouched.
                onError($"{instance.Id}: {exception.Message}");
            }
        }
        return rows;
    }

    private static bool MatchesAddress(MinecraftServer server, MinecraftServerAddress requested)
    {
        try
        {
            var parsed = MinecraftServers.ParseAddress(server.Address);
            return string.Equals(
                parsed.Format(), requested.Format(), StringComparison.OrdinalIgnoreCase);
        }
        catch (MinecraftServerException)
        {
            return false;
        }
    }

    private string Root(MinecraftInstance instance) => Path.GetFullPath(
        Path.Combine(
            workspace.World,
            instance.StorageRoot.Replace('/', Path.DirectorySeparatorChar)));

    private static LauncherServerBrowserView View(
        MinecraftInstance instance,
        MinecraftServer server) => new(
        $"{instance.Id}:{server.Name}",
        server.Name,
        server.Address,
        MinecraftPlugin.EcosystemId,
        Status: "saved")
    {
        Facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["instance"] = instance.Id,
            ["instanceName"] = instance.DisplayName,
            ["hidden"] = server.Hidden ? "yes" : "no",
            ["acceptTextures"] = server.AcceptTextures ? "yes" : "no",
            ["icon"] = server.HasIcon ? "yes" : "no",
        },
        CanJoin = true,
    };

    private static InvalidOperationException Refuse(string code, string message)
    {
        var exception = new InvalidOperationException($"{code}: {message}");
        exception.Data["code"] = code;
        return exception;
    }
}
