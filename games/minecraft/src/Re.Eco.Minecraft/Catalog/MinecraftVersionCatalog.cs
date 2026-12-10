namespace Re.Eco.Minecraft.Catalog;

/// <summary>A read-only Minecraft metadata catalog exposed to the shipping composition root.</summary>
internal interface IMinecraftVersionCatalog
{
    /// <summary>Lists Minecraft game versions: from the governed catalog once a refresh has stored
    /// one, otherwise live from the configured metadata source.</summary>
    Task<IReadOnlyList<MinecraftVersionInfo>> ListVersionsAsync(
        CancellationToken ct = default);

    /// <summary>Lists loader versions compatible with one Minecraft version, from the same governed
    /// or live source a version listing reads.</summary>
    Task<IReadOnlyList<MinecraftLoaderInfo>> ListLoadersAsync(
        string minecraftVersion,
        CancellationToken ct = default);

    /// <summary>Lists the Minecraft game versions one exact loader release declares compatible, from
    /// the same index a version listing reads. An empty list means the loader release is not in the
    /// catalog, so compatibility is unknown rather than "nothing is compatible".</summary>
    Task<IReadOnlyList<string>> CompatibleGameVersionsAsync(
        string loaderUid,
        string loaderVersion,
        CancellationToken ct = default);

    /// <summary>Lists every loader release of one family, one row per release, from a single catalog
    /// read. The compatibility label is the loader's declared Minecraft version, range, or
    /// <c>all</c> when the loader is game-version independent; a catalog-wide listing must not
    /// explode into one row per Minecraft version.</summary>
    Task<IReadOnlyList<MinecraftLoaderReleaseInfo>> ListLoaderVersionsAsync(
        string loader,
        string? minecraftVersion = null,
        CancellationToken ct = default);

    /// <summary>Reaches the metadata source for its current index, persists it as the governed
    /// catalog <c>version list</c> reads, and drops the on-disk index the engine's install and launch
    /// paths revalidate against, so a version published since the last fetch is picked up on the next
    /// operation rather than after the cache lifetime lapses. The live read happens first: a source
    /// that cannot be reached fails the refresh before either the governed catalog or the cached
    /// index is touched, so an installed instance stays launchable and listable offline.</summary>
    Task<CatalogRefreshResult> RefreshAsync(CancellationToken ct = default);
}

/// <summary>What a catalog refresh reached and invalidated.</summary>
internal sealed record CatalogRefreshResult(
    int VersionCount,
    bool IndexCacheCleared,
    bool CatalogStored,
    string? RefreshedUtc);

/// <summary>Metadata describing one Minecraft game version.</summary>
internal sealed record MinecraftVersionInfo(
    string Version,
    string? Name,
    string? ReleaseType,
    string? ReleaseTime,
    bool Recommended,
    bool Supported);

/// <summary>Metadata describing one loader version and its product support state.</summary>
internal sealed record MinecraftLoaderInfo(
    string Loader,
    string Uid,
    string Version,
    string? Name,
    string? ReleaseType,
    string? ReleaseTime,
    bool Recommended,
    bool Supported);

/// <summary>One loader release and the Minecraft compatibility it declares, from one catalog read.
/// The compatibility is a display label, never an expanded list of every matching game version.</summary>
internal sealed record MinecraftLoaderReleaseInfo(
    string MinecraftCompatibility,
    MinecraftLoaderInfo Loader);

/// <summary>Safe facade over the catalog created from a plugin's exact metadata source, backed by an
/// optional governed store. When a store is present and a refresh has run, reads replay the stored
/// index; otherwise they resolve the source live, so the launcher is usable before its first refresh
/// and offline-governed after it.</summary>
internal sealed class MinecraftVersionCatalog(
    MinecraftCatalog catalog,
    string metadataCache,
    MinecraftCatalogRegistry? governed = null)
    : IMinecraftVersionCatalog
{
    // The engine's disk cache (ReLibClientFactory) writes the source index here under this exact
    // name. Refresh drops this one file and nothing else: a pinned component is immutable, so the
    // 30-day component entries never go stale, and only the index gains new versions.
    private const string IndexCacheFile = "index.json";

    public async Task<IReadOnlyList<MinecraftVersionInfo>> ListVersionsAsync(
        CancellationToken ct = default)
    {
        var stored = await StoredIndexAsync(ct).ConfigureAwait(false);
        var entries = stored is not null
            ? MinecraftCatalog.ProjectVersions(stored)
            : await catalog.ListVersionsAsync(ct).ConfigureAwait(false);
        return entries.Select(entry => new MinecraftVersionInfo(
            entry.Version,
            entry.Name,
            entry.ReleaseType,
            entry.ReleaseTime,
            entry.Recommended,
            entry.Supported)).ToArray();
    }

    public async Task<IReadOnlyList<MinecraftLoaderInfo>> ListLoadersAsync(
        string minecraftVersion,
        CancellationToken ct = default)
    {
        var stored = await StoredIndexAsync(ct).ConfigureAwait(false);
        var entries = stored is not null
            ? MinecraftCatalog.ProjectLoaders(stored, minecraftVersion)
            : await catalog.ListLoadersAsync(minecraftVersion, ct).ConfigureAwait(false);
        return entries.Select(ToInfo).ToArray();
    }

    public async Task<IReadOnlyList<string>> CompatibleGameVersionsAsync(
        string loaderUid,
        string loaderVersion,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(loaderUid);
        ArgumentException.ThrowIfNullOrWhiteSpace(loaderVersion);
        var index = await StoredIndexAsync(ct).ConfigureAwait(false)
            ?? await catalog.ReadIndexAsync(ct).ConfigureAwait(false);
        var loader = index.FirstOrDefault(component =>
            component.IsLoader
            && string.Equals(component.Uid, loaderUid, StringComparison.Ordinal)
            && string.Equals(component.Version, loaderVersion, StringComparison.Ordinal));
        if (loader is null)
            return [];
        return MinecraftCatalog.ProjectVersions(index)
            .Where(version => MinecraftCatalog.IsCompatible(loader, version.Version))
            .Select(version => version.Version)
            .ToArray();
    }

    public async Task<IReadOnlyList<MinecraftLoaderReleaseInfo>> ListLoaderVersionsAsync(
        string loader,
        string? minecraftVersion = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(loader);
        var index = await StoredIndexAsync(ct).ConfigureAwait(false)
            ?? await catalog.ReadIndexAsync(ct).ConfigureAwait(false);
        var target = loader.Trim().ToLowerInvariant();
        return index
            .Where(component => component.IsLoader)
            .Where(component => minecraftVersion is null
                || MinecraftCatalog.IsCompatible(component, minecraftVersion))
            .Select(component => new
            {
                Component = component,
                Entry = MinecraftCatalog.ProjectLoader(component),
            })
            .Where(item => string.Equals(
                LoaderName(item.Entry.Profile), target, StringComparison.OrdinalIgnoreCase))
            .Select(item => new MinecraftLoaderReleaseInfo(
                item.Component.McVersion
                    ?? item.Component.McVersionRange
                    ?? "all",
                ToInfo(item.Entry)))
            .OrderByDescending(release => release.Loader.Recommended)
            .ThenByDescending(release => release.Loader.Version, VersionStringComparer.Instance)
            .ThenBy(release => release.Loader.Uid, StringComparer.Ordinal)
            .ToArray();
    }

    public async Task<CatalogRefreshResult> RefreshAsync(CancellationToken ct = default)
    {
        // Reach the source first. This is the read that fails when there is no network, and it must
        // fail before the governed catalog or the cached index is touched — dropping either and then
        // failing would leave a slower or less current launcher, not a broken one, but there is no
        // reason to pay even that.
        var index = await catalog.ReadIndexAsync(ct).ConfigureAwait(false);

        var stored = false;
        string? refreshedUtc = null;
        if (governed is not null)
        {
            refreshedUtc = DateTimeOffset.UtcNow.ToString("O");
            await governed.SaveAsync(index, refreshedUtc, ct).ConfigureAwait(false);
            stored = true;
        }

        var cleared = false;
        var indexFile = Path.Combine(metadataCache, IndexCacheFile);
        try
        {
            if (File.Exists(indexFile))
            {
                File.Delete(indexFile);
                cleared = true;
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // A cache that will not clear leaves the launcher no worse than before the refresh: the
            // next operation revalidates on its own lifetime. The live read already proved the
            // source is reachable, so the refresh reports the versions it saw and that the stale
            // index outlived the attempt rather than failing outright.
            cleared = false;
        }

        return new CatalogRefreshResult(
            MinecraftCatalog.ProjectVersions(index).Count, cleared, stored, refreshedUtc);
    }

    private async Task<IReadOnlyList<CatalogComponent>?> StoredIndexAsync(CancellationToken ct)
    {
        if (governed is null)
            return null;
        var snapshot = await governed.GetAsync(ct).ConfigureAwait(false);
        return snapshot?.Components;
    }

    private static MinecraftLoaderInfo ToInfo(MinecraftLoaderEntry entry) => new(
        LoaderName(entry.Profile),
        entry.Uid,
        entry.Version,
        entry.Name,
        entry.ReleaseType,
        entry.ReleaseTime,
        entry.Recommended,
        entry.Supported);

    private static string LoaderName(MinecraftProfile profile) => profile switch
    {
        MinecraftProfile.Fabric => "fabric",
        MinecraftProfile.Forge => "forge",
        MinecraftProfile.NeoForge => "neoforge",
        MinecraftProfile.Quilt => "quilt",
        MinecraftProfile.LiteLoader => "liteloader",
        _ => "unknown",
    };
}
