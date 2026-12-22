using ReLib.Mods.Abstractions;
using ReLib.Mods.Import.Importers;
using ReLib.Mods.Import.Models;

namespace Re.Eco.Minecraft.Packs.CurseForge;

/// <summary>CurseForge pack inspection through ReLib's canonical reader. The manifest, class-id
/// placement, override root and archive guards are ReLib's; this class supplies the platform's
/// keyed resolver and maps the result into the governed pack shape the planner consumes.</summary>
internal sealed class CurseForgePackArchive
{
    internal const string Manifest = "manifest.json";
    private readonly ICurseForgePackResolver _resolver;

    public CurseForgePackArchive(ICurseForgePackResolver resolver) =>
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));

    /// <summary>Inspects a CurseForge pack at <paramref name="path"/>.</summary>
    public async Task<InspectedPack> InspectAsync(string path, CancellationToken ct = default)
    {
        ModpackInspection? inspection;
        try
        {
            inspection = await CurseForgePackInspector
                .InspectAsync(path, new ResolverAdapter(_resolver), ct)
                .ConfigureAwait(false);
        }
        catch (ModpackImportException exception)
        {
            throw new PackResolutionException(exception.Message, exception);
        }

        if (inspection is null)
            throw new PackResolutionException(
                $"The archive has no '{Manifest}'; it is not a CurseForge modpack.");
        return PackInspectionAdapter.Map(inspection, "curseforge");
    }

    /// <summary>Inspects a CurseForge pack read from <paramref name="stream"/>. ReLib's reader is
    /// path-based, so the stream is staged in a temporary file and deleted before returning.</summary>
    public async Task<InspectedPack> InspectAsync(
        Stream stream,
        string? scratchDirectory = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var root = PackScratch.Ensure(scratchDirectory);
        var path = Path.Combine(root, $"cf-pack-{Guid.NewGuid():N}.zip");
        try
        {
            var file = new FileStream(
                path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920,
                FileOptions.Asynchronous);
            await using (file.ConfigureAwait(false))
                await stream.CopyToAsync(file, ct).ConfigureAwait(false);
            return await InspectAsync(path, ct).ConfigureAwait(false);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class ResolverAdapter(ICurseForgePackResolver resolver)
        : ICurseForgeFileResolver
    {
        public async Task<CurseForgeResolvedFile?> ResolveAsync(
            int projectId, int fileId, CancellationToken ct = default)
        {
            var file = await resolver.ResolveAsync(projectId, fileId, ct).ConfigureAwait(false);
            if (file is null)
                return null;

            return new CurseForgeResolvedFile
            {
                FileName = file.FileName,
                DownloadUrl = file.DownloadUrl.AbsoluteUri,
                Hashes = file.Hashes,
                ExactSize = file.ExactSize,
                ClassId = file.ClassId,
            };
        }
    }
}
