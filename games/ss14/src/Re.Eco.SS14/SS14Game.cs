using Re.Abi;
using Re.Accounts;
using Re.Product;

namespace Re.Eco.SS14;

/// <summary>One server listing with the non-fatal warnings a surface shows beside it.</summary>
public sealed record SS14ServerListResult(
    IReadOnlyList<SS14ServerView> Servers,
    IReadOnlyList<string> Warnings);

/// <summary>The local SS14 snapshot the status page, game card and doctor read. It is composed
/// only from durable state and local files.</summary>
public sealed record SS14LocalStatus(
    SS14StateDocument State,
    IReadOnlyList<SS14EngineInstall> Engines,
    IReadOnlyList<SS14ContentVersion> Versions,
    Account? Account,
    bool AccountsAvailable,
    bool Running,
    string Next)
{
    /// <summary>Shared broker health for the selected account and the SS14 capability, or null
    /// when no account is selected or the broker is unavailable.</summary>
    public AccountHealth? AccountHealth { get; init; }
}

/// <summary>The SS14 domain services over one module root. It owns hub aggregation, environment
/// resolution and the local status; the launch class owns the exact process.</summary>
public sealed class SS14Game
{
    /// <summary>Creates the domain over the independently testable services.</summary>
    public SS14Game(
        string root,
        SS14State state,
        SS14HubClient hubs,
        SS14ServerResolver resolver,
        SS14EngineCatalog engines,
        SS14ContentStore content,
        SS14Accounts? accounts,
        string authServerUrl,
        SS14ClientHost clientHost,
        Func<bool>? isRunning = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(authServerUrl);
        Root = Path.GetFullPath(root);
        State = state ?? throw new ArgumentNullException(nameof(state));
        Hubs = hubs ?? throw new ArgumentNullException(nameof(hubs));
        Resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        Engines = engines ?? throw new ArgumentNullException(nameof(engines));
        Content = content ?? throw new ArgumentNullException(nameof(content));
        Accounts = accounts;
        AuthServerUrl = NormalizeAuthServer(authServerUrl);
        ClientHost = clientHost ?? throw new ArgumentNullException(nameof(clientHost));
        _isRunning = isRunning ?? (() => false);
        Directory.CreateDirectory(Root);
    }

    /// <summary>The maximum simultaneous per-server probes while refreshing hubs or favorites.</summary>
    internal const int ProbeConcurrency = 8;

    private readonly Func<bool> _isRunning;
    private string? _pendingRedialReason;

    /// <summary>Records the engine-supplied reason for the next planned redial session. It is
    /// process-local because the play command and the platform's launch path are two views of the
    /// same handoff.</summary>
    internal void SetRedialReason(string? reason) =>
        _pendingRedialReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();

    /// <summary>Takes the pending reason once, so it reaches exactly one planned session.</summary>
    internal string? TakeRedialReason()
    {
        var reason = _pendingRedialReason;
        _pendingRedialReason = null;
        return reason;
    }

    /// <summary>Binds the module's durable state to the store the host activated it over.</summary>
    internal void BindStore(IStore store) => State.Bind(store);

    /// <summary>The module data root.</summary>
    public string Root { get; }
    /// <summary>Durable favorites, history and policy acceptance.</summary>
    public SS14State State { get; }
    /// <summary>Hub list and fallback fetch.</summary>
    public SS14HubClient Hubs { get; }
    /// <summary>Direct and hub-proxied server metadata.</summary>
    public SS14ServerResolver Resolver { get; }
    /// <summary>Robust engine and module cache.</summary>
    public SS14EngineCatalog Engines { get; }
    /// <summary>Robust content database.</summary>
    public SS14ContentStore Content { get; }
    /// <summary>The shared-account adapter, when the accounts module is installed.</summary>
    public SS14Accounts? Accounts { get; }
    /// <summary>The SS14 auth API base URL used in the launched environment.</summary>
    public string AuthServerUrl { get; }
    /// <summary>The loader/process adapter.</summary>
    public SS14ClientHost ClientHost { get; }

    /// <summary>Normalizes the configured SS14 auth base URL with one trailing slash.</summary>
    public static string NormalizeAuthServer(string value)
    {
        var trimmed = value.Trim();
        return trimmed.EndsWith('/') ? trimmed : trimmed + "/";
    }

    /// <summary>Every enabled hub in display order.</summary>
    public async Task<IReadOnlyList<SS14Hub>> HubListAsync(CancellationToken ct = default)
    {
        var document = await State.ReadAsync(ct).ConfigureAwait(false);
        return Hubs.Hubs(document.Hubs);
    }

    /// <summary>Lists every server reachable from the selected hubs, merging favorites and
    /// history so an offline hub failure never erases the user's own list.</summary>
    public async Task<SS14ServerListResult> ListServersAsync(
        SS14ServerFilter filter,
        bool refresh = false,
        bool offline = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var document = await State.ReadAsync(ct).ConfigureAwait(false);
        var hubs = Hubs.Hubs(document.Hubs)
            .Where(hub => string.IsNullOrWhiteSpace(filter.HubId)
                || string.Equals(hub.Id, filter.HubId, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (hubs.Length == 0 && !string.IsNullOrWhiteSpace(filter.HubId))
        {
            throw new SS14Exception(
                "ss14.hub-missing",
                $"No enabled hub has id '{filter.HubId}'.");
        }

        var favoriteAddresses = document.Favorites
            .Select(favorite => favorite.Address)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var history = document.History.ToDictionary(
            entry => entry.Address,
            entry => entry.LastConnectedAt,
            StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var views = new Dictionary<string, SS14ServerView>(StringComparer.OrdinalIgnoreCase);
        if (!offline && !filter.FavoritesOnly && !filter.HistoryOnly)
        {
            var snapshots = new SS14HubSnapshot?[hubs.Length];
            var failures = new string?[hubs.Length];
            await Parallel.ForEachAsync(
                Enumerable.Range(0, hubs.Length),
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = ProbeConcurrency,
                    CancellationToken = ct,
                },
                async (index, token) =>
                {
                    try
                    {
                        snapshots[index] = await Hubs.FetchAsync(hubs[index], refresh, token)
                            .ConfigureAwait(false);
                    }
                    catch (Exception exception)
                        when (exception is SS14Exception or HttpRequestException)
                    {
                        failures[index] = exception.Message;
                    }
                }).ConfigureAwait(false);
            for (var index = 0; index < hubs.Length; index++)
            {
                var hub = hubs[index];
                if (failures[index] is { } failure)
                {
                    warnings.Add($"{hub.Name}: {failure}");
                    continue;
                }
                if (snapshots[index] is not { } snapshot)
                    continue;
                if (snapshot.Warning is not null)
                    warnings.Add($"{hub.Name}: {snapshot.Warning}");
                foreach (var entry in snapshot.Servers)
                {
                    var view = SS14ServerResolver.FromHubEntry(hub.Id, entry, history);
                    var canonical = view.Address;
                    if (SS14Uris.TryParse(canonical, out var parsed))
                        canonical = parsed.Value;
                    view = view with
                    {
                        Address = canonical,
                        Favorite = favoriteAddresses.Contains(canonical),
                        InHistory = history.ContainsKey(canonical),
                    };
                    views.TryAdd(canonical, view);
                }
            }
        }

        var missing = document.Favorites
            .Select(favorite => (Favorite: favorite, Address: FavoriteAddress(favorite.Address)))
            .Where(item => !views.ContainsKey(item.Address))
            .ToArray();
        var resolved = new SS14ServerView?[missing.Length];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, missing.Length),
            new ParallelOptions
            {
                MaxDegreeOfParallelism = ProbeConcurrency,
                CancellationToken = ct,
            },
            async (index, token) =>
            {
                var (favorite, address) = missing[index];
                var known = offline
                    ? null
                    : await ResolveCachedAsync(address, token).ConfigureAwait(false);
                resolved[index] = new SS14ServerView(
                    address,
                    favorite.Name ?? known?.Name ?? address,
                    known?.Description,
                    known?.Players ?? 0,
                    known?.SoftMaxPlayers ?? 0,
                    known?.Tags ?? [],
                    known?.Region,
                    known?.Language,
                    known?.RolePlay,
                    known?.Whitelist ?? false,
                    known?.EighteenPlus ?? false,
                    Favorite: true,
                    InHistory: history.ContainsKey(address),
                    known?.AuthMode ?? SS14AuthMode.Optional,
                    known?.ForkId,
                    known?.EngineVersion,
                    known?.GameVersion,
                    known?.Map,
                    known?.RunLevel,
                    history.TryGetValue(address, out var last) ? last : null,
                    "favorite");
            }).ConfigureAwait(false);
        foreach (var view in resolved)
        {
            if (view is not null)
                views.TryAdd(view.Address, view);
        }
        foreach (var entry in document.History)
        {
            var address = FavoriteAddress(entry.Address);
            if (!views.ContainsKey(address))
            {
                views[address] = new SS14ServerView(
                    address,
                    entry.Name ?? address,
                    null,
                    0,
                    0,
                    [],
                    null,
                    null,
                    null,
                    false,
                    false,
                    favoriteAddresses.Contains(address),
                    InHistory: true,
                    SS14AuthMode.Optional,
                    null,
                    null,
                    null,
                    null,
                    null,
                    entry.LastConnectedAt,
                    "history");
            }
        }

        var filtered = SS14ServerFiltering.Apply(views.Values, filter);
        return new SS14ServerListResult(filtered, warnings);
    }

    /// <summary>Resolves one address, optionally pinning the hub used for the info proxy.</summary>
    public async Task<SS14ServerInfo> ResolveServerAsync(
        string address,
        string? hubId = null,
        CancellationToken ct = default)
    {
        var parsed = SS14Uris.Parse(address);
        var document = await State.ReadAsync(ct).ConfigureAwait(false);
        var hub = Hubs.Hubs(document.Hubs).FirstOrDefault(item =>
            string.IsNullOrWhiteSpace(hubId)
                ? item.Official
                : string.Equals(item.Id, hubId, StringComparison.OrdinalIgnoreCase));
        var info = await Resolver.ResolveAsync(parsed, hub, ct).ConfigureAwait(false);
        if (info is null)
        {
            throw new SS14Exception(
                "ss14.server-unreachable",
                $"The server '{parsed.Value}' did not answer /info.")
            {
                Next = "rl ss14 servers",
            };
        }
        if (info.Build is null || string.IsNullOrWhiteSpace(info.Build.EngineVersion))
        {
            throw new SS14Exception(
                "ss14.server-no-build",
                $"The server '{parsed.Value}' does not publish a build to resolve.");
        }
        return info;
    }

    /// <summary>Ensures the server's engine, content and engine modules are cached. A missing item
    /// is a typed consent refusal unless <paramref name="allowDownload"/> is set.</summary>
    public async Task<SS14ResolvedEnvironment> EnsureServerEnvironmentAsync(
        SS14ServerInfo info,
        bool allowDownload,
        IProgress<SS14Progress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (info.Build is not { } build || string.IsNullOrWhiteSpace(build.EngineVersion))
        {
            throw new SS14Exception(
                "ss14.server-no-build",
                "The server does not publish an engine version.");
        }
        var engineVersion = build.EngineVersion!;
        var content = await Content.InstallAsync(
            build, engineVersion, allowDownload, progress, ct).ConfigureAwait(false);
        var engineWasCached = File.Exists(Engines.EngineRecord(engineVersion));
        var engine = await Engines.EnsureEngineAsync(
            engineVersion, allowDownload, progress, ct: ct).ConfigureAwait(false);
        var dependencies = await Content.DependenciesAsync(content.Version.Id, ct)
            .ConfigureAwait(false);
        var resolvedModules = await ResolveModulesAsync(
            engine.Version, dependencies.Modules, allowDownload, progress, ct)
            .ConfigureAwait(false);
        await Content.SetResolvedModulesAsync(content.Version.Id, resolvedModules, ct)
            .ConfigureAwait(false);
        return new SS14ResolvedEnvironment(
            engine.Version,
            content.Version.Id,
            [.. resolvedModules.Keys],
            EngineDownloaded: !engineWasCached,
            ContentDownloaded: content.Downloaded);
    }

    /// <summary>Ensures one bundle's base content and engine are cached.</summary>
    public async Task<(SS14BundlePrepared Bundle, SS14ResolvedEnvironment Environment)>
        EnsureBundleEnvironmentAsync(
            SS14BundleInspection inspection,
            bool allowDownload,
            IProgress<SS14Progress>? progress = null,
            CancellationToken ct = default)
    {
        var prepared = await SS14Bundles.PrepareAsync(
            inspection, Content, allowDownload, progress, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(prepared.EngineVersion))
        {
            var deps = await Content.DependenciesAsync(prepared.Version.Id, ct)
                .ConfigureAwait(false);
            prepared = prepared with { EngineVersion = deps.EngineVersion };
        }
        if (string.IsNullOrWhiteSpace(prepared.EngineVersion))
        {
            throw new SS14Exception(
                "ss14.bundle-engine",
                "The bundle has no resolvable engine version.");
        }
        var engineWasCached = File.Exists(Engines.EngineRecord(prepared.EngineVersion));
        var engine = await Engines.EnsureEngineAsync(
            prepared.EngineVersion, allowDownload, progress, ct: ct).ConfigureAwait(false);
        var resolvedModules = await ResolveModulesAsync(
            engine.Version, prepared.Modules, allowDownload, progress, ct)
            .ConfigureAwait(false);
        await Content.SetResolvedModulesAsync(prepared.Version.Id, resolvedModules, ct)
            .ConfigureAwait(false);
        return (
            prepared with
            {
                EngineVersion = engine.Version,
                Modules = [.. resolvedModules.Keys],
            },
            new SS14ResolvedEnvironment(
                engine.Version,
                prepared.Version.Id,
                [.. resolvedModules.Keys],
                !engineWasCached,
                ContentDownloaded: false)
            {
                OverlayZip = prepared.OverlayZip,
                ModuleVersions = resolvedModules,
            });
    }

    /// <summary>Client session logs, newest first.</summary>
    public IReadOnlyList<string> LogFiles()
    {
        var directory = ClientHost.LogsDirectory;
        if (!Directory.Exists(directory))
            return [];
        return [.. Directory.EnumerateFiles(directory, "client-*.log")
            .OrderByDescending(path => File.GetLastWriteTimeUtc(path))];
    }

    /// <summary>Reads the newest client log, or a named one, with a bounded tail.</summary>
    public async Task<(string Path, string Text)?> ReadLogAsync(
        string? name = null, int tailLines = 200, CancellationToken ct = default)
    {
        if (tailLines < 0)
            throw new SS14Exception("ss14.log-tail", "--tail cannot be negative.");
        var files = LogFiles();
        var path = string.IsNullOrWhiteSpace(name)
            ? files.FirstOrDefault()
            : files.FirstOrDefault(file => string.Equals(
                Path.GetFileName(file), Path.GetFileName(name), StringComparison.Ordinal));
        if (path is null || !File.Exists(path))
            return null;
        var lines = await File.ReadAllLinesAsync(path, ct).ConfigureAwait(false);
        var tail = tailLines == 0 ? [] : lines.TakeLast(tailLines);
        return (path, string.Join('\n', tail));
    }

    /// <summary>Reads local state only. The status never fetches a hub or a server.</summary>
    public async Task<SS14LocalStatus> StatusAsync(CancellationToken ct = default)
    {
        var document = await State.ReadAsync(ct).ConfigureAwait(false);
        var engines = Engines.ListInstalled();
        var versions = await Content.ListVersionsAsync(ct).ConfigureAwait(false);
        Account? account = null;
        AccountHealth? accountHealth = null;
        var accountsAvailable = Accounts is not null;
        if (Accounts is not null)
        {
            try
            {
                account = await Accounts.SelectedAsync(ct).ConfigureAwait(false);
                if (account is not null)
                    accountHealth = Accounts.Health(account);
            }
            catch (Exception exception) when (exception is AccountProviderException)
            {
            }
        }
        var snapshot = new SS14LocalStatus(
            document,
            engines,
            versions,
            account,
            accountsAvailable,
            _isRunning(),
            string.Empty)
        {
            AccountHealth = accountHealth,
        };
        return snapshot with { Next = SS14Next.Command(snapshot) };
    }

    /// <summary>Resolves one bundle path and returns its inspection.</summary>
    public static Task<SS14BundleInspection> InspectBundleAsync(
        string path, CancellationToken ct = default) => SS14Bundles.InspectAsync(path, ct);

    private async Task<Dictionary<string, string>> ResolveModulesAsync(
        string engineVersion,
        IReadOnlyList<string> names,
        bool allowDownload,
        IProgress<SS14Progress>? progress,
        CancellationToken ct)
    {
        var installed = await Engines.EnsureModulesAsync(
            engineVersion, names, allowDownload, progress, ct: ct).ConfigureAwait(false);
        return installed.ToDictionary(
            module => module.Name,
            module => module.Version,
            StringComparer.Ordinal);
    }

    private static string FavoriteAddress(string address) =>
        SS14Uris.TryParse(address, out var parsed) ? parsed.Value : address;

    private async Task<SS14ServerView?> ResolveCachedAsync(string address, CancellationToken ct)
    {
        try
        {
            var info = await Resolver.ResolveAsync(SS14Uris.Parse(address), null, ct)
                .ConfigureAwait(false);
            return info is null ? null : SS14ServerResolver.ToView(info);
        }
        catch (Exception exception) when (exception is SS14Exception or HttpRequestException)
        {
            return null;
        }
    }
}

/// <summary>Chooses the one command a person should run next from the local status snapshot.</summary>
public static class SS14Next
{
    /// <summary>The prose next step, kept for text surfaces.</summary>
    public static string Command(SS14LocalStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (!status.AccountsAvailable)
            return "install the accounts module: rl module registry install accounts";
        return string.IsNullOrWhiteSpace(status.State.LastServerAddress)
            || status.Engines.Count == 0
            ? "rl ss14 servers"
            : "rl ss14 play " + status.State.LastServerAddress;
    }

    /// <summary>The exact next command for the same state.</summary>
    public static LauncherNextCommand TypedCommand(SS14LocalStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (!status.AccountsAvailable)
            return new LauncherNextCommand("module registry install", ["accounts"]);
        return string.IsNullOrWhiteSpace(status.State.LastServerAddress)
            || status.Engines.Count == 0
            ? new LauncherNextCommand("ss14 servers", [])
            : new LauncherNextCommand("ss14 play", [status.State.LastServerAddress]);
    }
}
