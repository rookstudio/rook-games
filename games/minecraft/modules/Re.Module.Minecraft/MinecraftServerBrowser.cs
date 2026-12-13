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
/// carries no players, latency or favorite flag, so those fields stay empty instead of guessed.</summary>
internal sealed class MinecraftServerBrowser(
    Func<IStore> store,
    KernelWorkspace workspace) : IServerBrowser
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
        var instances = await new MinecraftInstanceRegistry(store())
            .ListAsync(ct)
            .ConfigureAwait(false);
        var rows = new List<LauncherServerBrowserView>();
        string? warning = null;
        foreach (var instance in instances)
        {
            ct.ThrowIfCancellationRequested();
            IReadOnlyList<MinecraftServer> servers;
            try
            {
                servers = MinecraftServers.List(Root(instance));
            }
            catch (MinecraftServerException exception)
            {
                // One unreadable list must not hide every other instance's entries. The platform
                // renders the first advisory; the skipped list keeps its file untouched.
                warning ??= $"{instance.Id}: {exception.Message}";
                continue;
            }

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
    };
}
