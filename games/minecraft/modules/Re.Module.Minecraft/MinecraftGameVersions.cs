using Re.Abi;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Catalog;
using Re.Eco.Minecraft.Instances;
using Re.Product;
using ReLib.Meta.Abstractions;

namespace Re.Module.Minecraft;

/// <summary>Minecraft's selectable game versions over the same catalog the version commands read,
/// narrowed to what the instance's pinned loader declares compatible. The installed row is marked
/// from the instance's own game version; the catalog's release type is the channel. The version
/// list is display-only: Minecraft installs through the instance plan, not an in-place client
/// update, so this object implements no <see cref="IGameUpdate"/>.</summary>
internal sealed class MinecraftGameVersions(
    Func<IStore> store,
    Func<IMinecraftVersionCatalog> catalog) : IGameVersions
{
    private const string CatalogSource = "catalog";
    private const string InstalledSource = "installed";

    /// <inheritdoc />
    public string GameId => MinecraftReadiness.EcosystemId;

    /// <inheritdoc />
    public async Task<IReadOnlyList<GameVersionInfo>> ListAsync(
        string? instanceId,
        CancellationToken ct = default)
    {
        var instances = new MinecraftInstanceRegistry(store());
        MinecraftInstance? instance;
        if (instanceId is { Length: > 0 })
        {
            instance = await instances.GetAsync(instanceId, ct).ConfigureAwait(false);
            if (instance is null)
            {
                throw new GameUpdateException(
                    GameUpdateErrorCodes.NoInstance,
                    $"Minecraft instance '{instanceId}' does not exist. "
                    + "Run: rl minecraft instance list");
            }
        }
        else
        {
            instance = await instances.SelectedAsync(ct).ConfigureAwait(false)
                ?? (await instances.ListAsync(ct).ConfigureAwait(false)).FirstOrDefault();
        }

        IReadOnlyList<MinecraftVersionInfo> versions;
        try
        {
            versions = await catalog().ListVersionsAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.CheckFailed,
                $"Could not list Minecraft versions: {exception.Message}");
        }

        IReadOnlySet<string>? compatible = null;
        string? loaderNote = null;
        if (instance?.Loader is { } loader)
        {
            var declared = await catalog()
                .CompatibleGameVersionsAsync(loader.Uid, loader.Version, ct)
                .ConfigureAwait(false);
            if (declared.Count != 0)
                compatible = declared.ToHashSet(StringComparer.Ordinal);
            loaderNote = $"pinned {LoaderName(loader.Uid)} {loader.Version}"
                + (compatible is null ? "; compatibility unknown" : string.Empty);
        }

        var installed = instance?.GameVersion;
        var rows = versions
            .Where(version => compatible is null || compatible.Contains(version.Version))
            .Select(version => new GameVersionInfo(
                version.Version,
                Channel(version.ReleaseType),
                Label: version.Name,
                Installed: string.Equals(version.Version, installed, StringComparison.Ordinal),
                SizeBytes: null,
                Source: CatalogSource)
            {
                Notes = loaderNote is null ? [] : [loaderNote],
            })
            .ToList();

        if (installed is { Length: > 0 }
            && !rows.Any(row => string.Equals(row.Version, installed, StringComparison.Ordinal)))
        {
            rows.Insert(0, new GameVersionInfo(
                installed,
                Channel: null,
                Label: null,
                Installed: true,
                SizeBytes: null,
                Source: InstalledSource)
            {
                Notes =
                [
                    loaderNote is null
                        ? "recorded by the instance; the catalog no longer lists it"
                        : $"recorded by the instance; {loaderNote}",
                ],
            });
        }

        return rows;
    }

    private static string? Channel(string? releaseType) => releaseType?.ToLowerInvariant() switch
    {
        "release" or "stable" => "release",
        "snapshot" or "beta" or "pre-release" or "prerelease" or "rc" => "snapshot",
        null or "" => null,
        _ => releaseType,
    };

    private static string LoaderName(string uid) => uid switch
    {
        WellKnownUids.Fabric => "Fabric",
        WellKnownUids.Quilt => "Quilt",
        WellKnownUids.Forge => "Forge",
        WellKnownUids.NeoForge => "NeoForge",
        WellKnownUids.LiteLoader => "LiteLoader",
        _ => uid,
    };
}
