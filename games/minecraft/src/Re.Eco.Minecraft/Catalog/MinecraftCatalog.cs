using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Components;
using ReLib.Meta.Abstractions.Sourcing;

namespace Re.Eco.Minecraft.Catalog;

/// <summary>Builds product-facing Minecraft and loader catalogs from an injected metadata source.
/// Cache, offline, and network policy remain properties of that source.
///
/// <para>The projection from a resolved index to versions and loaders is pure and lives in the
/// static <see cref="ProjectVersions"/> and <see cref="ProjectLoaders"/> so the same logic serves a
/// live source read and a governed catalog replayed from durable state — a stored index and a live
/// one produce byte-identical listings.</para></summary>
internal sealed class MinecraftCatalog(IMetaSource source)
{
    private readonly IMetaSource _source = source ?? throw new ArgumentNullException(nameof(source));

    /// <summary>Reads the source index once and projects it to the neutral component shape the
    /// catalog and the governed store both derive versions and loaders from. This is the single
    /// live read a refresh proves reachability with and then persists.</summary>
    public async Task<IReadOnlyList<CatalogComponent>> ReadIndexAsync(CancellationToken ct = default)
    {
        var index = await _source.GetIndexAsync(ct).ConfigureAwait(false);
        return index.Select(component => new CatalogComponent(
            component.Kind == ComponentKind.Loader,
            component.Uid,
            component.Version,
            component.Name,
            component.ReleaseType,
            component.ReleaseTime,
            component.Recommended,
            component.McVersion,
            component.McVersionRange)).ToArray();
    }

    public async Task<IReadOnlyList<MinecraftVersionEntry>> ListVersionsAsync(
        CancellationToken ct = default) =>
        ProjectVersions(await ReadIndexAsync(ct).ConfigureAwait(false));

    public async Task<IReadOnlyList<MinecraftLoaderEntry>> ListLoadersAsync(
        string minecraftVersion,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);
        return ProjectLoaders(await ReadIndexAsync(ct).ConfigureAwait(false), minecraftVersion);
    }

    /// <summary>Projects a resolved index to the Minecraft game versions it offers, newest first.</summary>
    public static IReadOnlyList<MinecraftVersionEntry> ProjectVersions(
        IReadOnlyList<CatalogComponent> index) =>
        index
            .Where(component =>
                !component.IsLoader
                && string.Equals(component.Uid, WellKnownUids.Minecraft, StringComparison.Ordinal))
            .Select(component => new MinecraftVersionEntry(
                component.Version,
                component.Name,
                component.ReleaseType,
                component.ReleaseTime,
                component.Recommended,
                Supported: true))
            .OrderByDescending(component => ParseTimestamp(component.ReleaseTime))
            .ThenByDescending(component => component.Version, VersionStringComparer.Instance)
            .ToArray();

    /// <summary>Projects a resolved index to the loader versions compatible with one Minecraft
    /// version, in the product's display order.</summary>
    public static IReadOnlyList<MinecraftLoaderEntry> ProjectLoaders(
        IReadOnlyList<CatalogComponent> index,
        string minecraftVersion) =>
        index
            .Where(component => component.IsLoader)
            .Where(component => IsCompatible(component, minecraftVersion))
            .Select(ProjectLoader)
            .OrderBy(component => component.Profile)
            .ThenByDescending(component => component.Recommended)
            .ThenByDescending(component => ParseTimestamp(component.ReleaseTime))
            .ThenByDescending(component => component.Version, VersionStringComparer.Instance)
            .ThenBy(component => component.Uid, StringComparer.Ordinal)
            .ToArray();

    /// <summary>Projects one loader component without a compatibility filter, so a catalog-wide
    /// listing can decide compatibility once instead of re-walking the whole index per version.</summary>
    public static MinecraftLoaderEntry ProjectLoader(CatalogComponent component) => new(
        Profile(component.Uid),
        component.Uid,
        component.Version,
        component.Name,
        component.ReleaseType,
        component.ReleaseTime,
        component.Recommended,
        // Supported means the launcher installs and launches this loader through a ReLib tier —
        // every loader we map to a known profile qualifies; an unmapped uid (e.g. Rift, with no
        // metadata source) stays unsupported and hidden without --include-unsupported.
        Supported: Profile(component.Uid) != MinecraftProfile.UnknownLoader);

    private static MinecraftProfile Profile(string uid) => uid switch
    {
        WellKnownUids.Fabric => MinecraftProfile.Fabric,
        WellKnownUids.Forge => MinecraftProfile.Forge,
        WellKnownUids.NeoForge => MinecraftProfile.NeoForge,
        WellKnownUids.Quilt => MinecraftProfile.Quilt,
        WellKnownUids.LiteLoader => MinecraftProfile.LiteLoader,
        _ => MinecraftProfile.UnknownLoader,
    };

    internal static bool IsCompatible(CatalogComponent candidate, string minecraftVersion)
    {
        if (candidate.McVersion is not null)
            return string.Equals(candidate.McVersion, minecraftVersion, StringComparison.Ordinal);

        if (candidate.McVersionRange is not null)
            return VersionRange.Contains(candidate.McVersionRange, minecraftVersion);

        return true;
    }

    private static DateTimeOffset ParseTimestamp(string? value) =>
        DateTimeOffset.TryParse(value, out var parsed) ? parsed : DateTimeOffset.MinValue;
}
