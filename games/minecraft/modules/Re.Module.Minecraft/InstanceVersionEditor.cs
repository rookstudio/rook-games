using Re.Eco.Minecraft.Catalog;
using Re.Eco.Minecraft.Instances;
using Re.Product;
using ReLib.Meta.Abstractions;

namespace Re.Module.Minecraft;

/// <summary>Reads and edits the version pin of one inspected Minecraft instance. Choices come from
/// the catalog the version commands already read; saving performs no catalog or network read, so a
/// typed version or loader release still saves offline and an instance is never left unlaunchable
/// because metadata is unreachable.</summary>
internal static class InstanceVersionEditor
{
    private const string Vanilla = "vanilla";

    private static readonly IReadOnlyDictionary<string, LoaderFamily> LoaderFamilies =
        new Dictionary<string, LoaderFamily>(StringComparer.OrdinalIgnoreCase)
        {
            ["fabric"] = new("fabric", WellKnownUids.Fabric, "Fabric"),
            [WellKnownUids.Fabric] = new("fabric", WellKnownUids.Fabric, "Fabric"),
            ["quilt"] = new("quilt", WellKnownUids.Quilt, "Quilt"),
            [WellKnownUids.Quilt] = new("quilt", WellKnownUids.Quilt, "Quilt"),
            ["forge"] = new("forge", WellKnownUids.Forge, "Forge"),
            [WellKnownUids.Forge] = new("forge", WellKnownUids.Forge, "Forge"),
            ["neoforge"] = new("neoforge", WellKnownUids.NeoForge, "NeoForge"),
            [WellKnownUids.NeoForge] = new("neoforge", WellKnownUids.NeoForge, "NeoForge"),
            ["liteloader"] = new("liteloader", WellKnownUids.LiteLoader, "LiteLoader"),
            [WellKnownUids.LiteLoader] = new("liteloader", WellKnownUids.LiteLoader, "LiteLoader"),
        };

    /// <summary>Projects one instance's version, loader, additional pins and required Java hint
    /// for the editor readout.</summary>
    public static EditorComponents Read(MinecraftInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var pins = instance.Components
            .Where(component => !MinecraftComponents.ReservedUids.Contains(component.Uid))
            .OrderBy(component => component.Order)
            .ThenBy(component => component.Uid, StringComparer.Ordinal)
            .Select(component => component.Enabled
                ? $"{component.Uid} {component.Version}"
                : $"{component.Uid} {component.Version} (disabled)")
            .ToArray();
        return new EditorComponents(
            instance.GameVersion,
            MinecraftLauncherView.LoaderToken(instance.Loader),
            instance.Loader?.Version ?? string.Empty,
            pins,
            instance.Java.RequiredMajor is { } required ? $"Java {required}" : "automatic");
    }

    /// <summary>Lists selectable versions and/or loader releases for one requested version and
    /// loader. The version list includes snapshots; loader releases are the catalog's compatible
    /// releases for the requested game version and family, newest first.</summary>
    public static async Task<EditorChoices> ChoicesAsync(
        IMinecraftVersionCatalog catalog,
        string version,
        string loader,
        bool includeVersions,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ct.ThrowIfCancellationRequested();

        var family = ParseLoader(loader);
        var requestedVersion = (version ?? string.Empty).Trim();

        var versions = Array.Empty<string>();
        if (includeVersions)
        {
            IReadOnlyList<MinecraftVersionInfo> listed;
            try
            {
                listed = await catalog.ListVersionsAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                throw Refusal(
                    "Minecraft versions could not be loaded from the catalog; type a version instead.");
            }

            versions = listed
                .Where(entry => entry.Supported)
                .OrderByDescending(entry => ParseTime(entry.ReleaseTime))
                .ThenByDescending(entry => entry.Version, VersionStringComparer.Instance)
                .Select(entry => entry.Version)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        }

        var loaders = Array.Empty<string>();
        if (family is { } selected && requestedVersion.Length != 0)
        {
            try
            {
                MinecraftInstanceRules.MetadataId(requestedVersion, nameof(version));
            }
            catch (ArgumentException)
            {
                throw Refusal("The Minecraft version is not a valid version id.");
            }

            IReadOnlyList<MinecraftLoaderReleaseInfo> listed;
            try
            {
                listed = await catalog
                    .ListLoaderVersionsAsync(selected.Token, requestedVersion, ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                throw Refusal(
                    $"{selected.Display} versions could not be loaded from the catalog; "
                    + "type a loader version instead.");
            }

            loaders = listed
                .Where(release => release.Loader.Supported)
                .Where(release => string.Equals(
                    release.Loader.Loader, selected.Token, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(release => ParseTime(release.Loader.ReleaseTime))
                .ThenByDescending(
                    release => release.Loader.Version, VersionStringComparer.Instance)
                .Select(release => release.Loader.Version)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        }

        return new EditorChoices(versions, loaders);
    }

    /// <summary>Saves one inspected instance's game version and loader pin through the registry's
    /// existing version operation. Validation is the descriptor's own rule set, so a typed version
    /// saves offline; unrelated pins, launch settings, pack state, selection and files are kept.</summary>
    public static async Task SaveAsync(
        MinecraftInstanceRegistry registry,
        MinecraftInstance instance,
        string version,
        string loader,
        string loaderVersion,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(instance);
        ct.ThrowIfCancellationRequested();

        var gameVersion = ValidateVersion(version);
        var family = ParseLoader(loader);
        MinecraftLoader? pinned = null;
        if (family is { } selected)
        {
            var release = (loaderVersion ?? string.Empty).Trim();
            if (release.Length == 0)
                throw Refusal($"{selected.Display} needs a loader version, or choose vanilla.");
            try
            {
                pinned = MinecraftInstanceRules.Loader(
                    new MinecraftLoader(selected.Uid, release), nameof(loader));
            }
            catch (ArgumentException exception)
            {
                throw Refusal(exception.Message);
            }
        }

        try
        {
            await registry
                .SetVersionAsync(instance.Id, gameVersion, pinned, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (MinecraftInstanceNotFoundException)
        {
            throw Refusal("The instance no longer exists; reopen the editor.");
        }
        catch (ArgumentException exception)
        {
            throw Refusal(exception.Message);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw Refusal("The version change could not be saved.");
        }
    }

    private static string ValidateVersion(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            throw Refusal("Enter a Minecraft version or choose one from the catalog.");
        try
        {
            return MinecraftInstanceRules.MetadataId(trimmed, nameof(value));
        }
        catch (ArgumentException)
        {
            throw Refusal("The Minecraft version is not a valid version id.");
        }
    }

    private static LoaderFamily? ParseLoader(string? loader)
    {
        var token = (loader ?? string.Empty).Trim();
        if (token.Length == 0 || string.Equals(token, Vanilla, StringComparison.OrdinalIgnoreCase))
            return null;
        if (LoaderFamilies.TryGetValue(token, out var family))
            return family;
        throw Refusal(
            "That loader is unsupported; choose vanilla, Fabric, Quilt, Forge, NeoForge or "
            + "LiteLoader.");
    }

    private static DateTimeOffset ParseTime(string? value) =>
        DateTimeOffset.TryParse(value, out var parsed) ? parsed : DateTimeOffset.MinValue;

    private static SurfaceEditException Refusal(string message) =>
        new(SurfaceErrorCodes.SurfaceEditRejected, message);

    private sealed record LoaderFamily(string Token, string Uid, string Display);
}
