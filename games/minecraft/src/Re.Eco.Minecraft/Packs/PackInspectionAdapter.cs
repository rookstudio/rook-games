using ReLib.Mods.Abstractions;
using ReLib.Mods.Abstractions.Models;
using ReLib.Mods.Import;
using ReLib.Mods.Import.Models;

namespace Re.Eco.Minecraft.Packs;

/// <summary>Translates ReLib's pure pack inspection into this platform's governed pack surface.
/// ReLib owns the format details, the archive guards and the digest computation; this adapter only
/// proves the results fit the platform's limits and turns them into the exact shapes the planner
/// consumes. Refusals stay typed and name the archive entry, so a person sees why a pack will not
/// become effects.</summary>
internal static class PackInspectionAdapter
{
    public static async Task<InspectedPack> InspectAsync(
        string path,
        ImportPackFormat format,
        string formatName,
        CancellationToken ct = default)
    {
        ModpackInspection? inspection;
        try
        {
            inspection = await ModpackInspector
                .InspectAsync(path, format, ct)
                .ConfigureAwait(false);
        }
        catch (ModpackImportException exception)
        {
            throw new PackResolutionException(exception.Message, exception);
        }

        if (inspection is null)
            throw new PackResolutionException(format switch
            {
                ImportPackFormat.MrPack =>
                    "The archive has no 'modrinth.index.json'; it is not a Modrinth modpack.",
                ImportPackFormat.MultiMc =>
                    "The archive has no 'mmc-pack.json'; it is not a Prism or MultiMC instance.",
                _ => $"The archive is not a recognized {formatName} pack.",
            });
        return Map(inspection, formatName);
    }

    /// <summary>Stages a caller-supplied archive so the same path-based, bounded inspection runs.
    /// Only used by in-memory callers (tests and export round-trips); every file this writes is
    /// deleted before the method returns.</summary>
    public static async Task<InspectedPack> InspectAsync(
        Stream stream,
        ImportPackFormat format,
        string formatName,
        string? scratchDirectory = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var root = PackScratch.Ensure(scratchDirectory);
        var path = Path.Combine(root, $"re-pack-{Guid.NewGuid():N}.zip");
        try
        {
            var file = new FileStream(
                path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920,
                FileOptions.Asynchronous);
            await using (file.ConfigureAwait(false))
                await stream.CopyToAsync(file, ct).ConfigureAwait(false);
            return await InspectAsync(path, format, formatName, ct).ConfigureAwait(false);
        }
        finally
        {
            File.Delete(path);
        }
    }

    internal static InspectedPack Map(ModpackInspection inspection, string formatName)
    {
        if (inspection.Files.Count + inspection.Overrides.Count > PackArchiveGuard.MaxEntries)
            throw new PackResolutionException(
                $"The pack declares more than {PackArchiveGuard.MaxEntries} staged entries.");

        var downloads = new List<PackDownload>(inspection.Files.Count);
        foreach (var file in inspection.Files)
        {
            if (file.Size < 0 || file.Size > PackArchiveGuard.MaxEntryBytes)
                throw new PackResolutionException(
                    $"Pack file '{file.Path}' exceeds the {PackArchiveGuard.MaxEntryBytes}-byte limit.");

            var mirrors = new List<Uri>(file.Downloads.Count);
            foreach (var download in file.Downloads)
            {
                if (!Uri.TryCreate(download, UriKind.Absolute, out var uri) ||
                    uri.Scheme != Uri.UriSchemeHttps ||
                    !string.IsNullOrEmpty(uri.UserInfo))
                    throw new PackResolutionException(
                        $"Pack file '{file.Path}' has no usable HTTPS download.");
                mirrors.Add(uri);
            }
            if (mirrors.Count == 0)
                throw new PackResolutionException(
                    $"Pack file '{file.Path}' has no usable HTTPS download.");

            var hashes = Hashes(file.Hashes);
            if (hashes.Count == 0)
                throw new PackResolutionException(
                    $"Pack file '{file.Path}' publishes no supported digest.");
            downloads.Add(new PackDownload(
                file.Path,
                mirrors,
                hashes,
                file.Size,
                file.ProviderProjectId,
                file.ProviderVersionId));
        }

        var overrides = new List<PackOverride>(inspection.Overrides.Count);
        long overrideBytes = 0;
        foreach (var item in inspection.Overrides)
        {
            if (item.Size < 0 || item.Size > PackArchiveGuard.MaxEntryBytes)
                throw new PackResolutionException(
                    $"Pack override '{item.Path}' exceeds the {PackArchiveGuard.MaxEntryBytes}-byte limit.");
            overrideBytes = checked(overrideBytes + item.Size);
            if (overrideBytes > PackArchiveGuard.MaxTotalBytes)
                throw new PackResolutionException(
                    $"The pack's overrides exceed {PackArchiveGuard.MaxTotalBytes} bytes.");

            var archiveEntry = item.ArchiveEntry;
            if (string.IsNullOrWhiteSpace(archiveEntry))
                throw new PackResolutionException(
                    $"Pack override '{item.Path}' has no archive entry.");

            var hashes = Hashes(item.Hashes);
            if (hashes.Count == 0)
                throw new PackResolutionException(
                    $"Pack override '{item.Path}' publishes no supported digest.");
            overrides.Add(new PackOverride(archiveEntry, item.Path, hashes, item.Size));
        }

        return new InspectedPack(
            formatName,
            inspection.Name,
            inspection.VersionId,
            PackArchiveGuard.Slug(inspection.Name),
            inspection.Roots
                .Select(root => new PackComponentRoot(root.Uid, root.Version))
                .ToArray(),
            downloads,
            overrides,
            []);
    }

    private static IReadOnlyDictionary<string, string> Hashes(ModpackFileHashes hashes)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(hashes.Sha512))
            map["sha512"] = hashes.Sha512.ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(hashes.Sha256))
            map["sha256"] = hashes.Sha256.ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(hashes.Sha1))
            map["sha1"] = hashes.Sha1.ToLowerInvariant();
        return map;
    }
}
