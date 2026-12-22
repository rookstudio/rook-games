using System.IO.Compression;
using Re.Cli.UiKit;
using Re.GameKit;
using Re.Eco.Minecraft.Instances;
using ReLib.Meta.Abstractions;

namespace Re.Module.Minecraft;

/// <summary>Convention-based store for the per-instance icon a rich listing previews in the
/// terminal. An icon lives at <c>&lt;directory&gt;/&lt;id&gt;.png</c> keyed by instance id, with no
/// descriptor field on the instance and no persistence migration: a <c>pack import</c> writes the
/// modpack's own bundled icon here, and an instance without one gets a deterministic block icon
/// tinted by its loader's brand colour synthesized on first read, so a card is never blank. The
/// bytes are a plain raster a surface reads back with <see cref="Pixels"/>, uniform whether they came
/// from a modpack or were procedurally drawn. Brand-colour knowledge lives here in the product,
/// never in the neutral renderer or vocabulary. An instance id that is a Windows reserved device
/// stem (<c>con</c>, <c>nul</c>, <c>com1</c>, …) gets an underscore-prefixed file name, so the
/// portable cache path is the same on every platform; slugs never start with an underscore.</summary>
internal sealed class InstanceIconStore(string directory, string? scratchDirectory = null)
{
    private readonly string _scratchDirectory = string.IsNullOrWhiteSpace(scratchDirectory)
        ? Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(directory)) ?? Path.GetFullPath(directory),
            "tmp")
        : Path.GetFullPath(scratchDirectory);

    // Cap a bundled icon so a hostile archive cannot write an unbounded file into the cache.
    private const long MaxIconBytes = 4 * 1024 * 1024;

    // Bundled-icon entry names seen across pack formats, most specific first.
    private static readonly string[] IconEntryNames =
        ["overrides/icon.png", "client-overrides/icon.png", "icon.png"];

    /// <summary>The icon path for an instance id, whether or not the file exists yet.</summary>
    public string PathFor(string instanceId) => Path.Combine(directory, FileName(instanceId));

    /// <summary>The icon path for an instance, synthesizing a brand-tinted procedural block icon on
    /// first read when no real icon was imported, so every card is illustrated offline.</summary>
    public string Ensure(MinecraftInstance instance)
    {
        var path = PathFor(instance.Id);
        if (!File.Exists(path))
            WriteProcedural(instance);
        return path;
    }

    /// <summary>Extracts a bundled icon from a modpack archive into an instance's icon slot,
    /// overwriting any prior icon. Best-effort: a pack with no bundled icon leaves the slot for a
    /// procedural fallback, and any read failure is swallowed so an import never fails over its
    /// icon.</summary>
    public void ExtractFromArchive(string instanceId, string archivePath)
    {
        try
        {
            using var archive = ZipFile.OpenRead(archivePath);
            var entry = FindIcon(archive);
            if (entry is null)
                return;
            using var source = entry.Open();
            using var bounded = new MemoryStream();
            CopyBounded(source, bounded, MaxIconBytes);
            using var set = Confined();
            set.Write(Relative(instanceId), bounded.ToArray());
            set.Commit();
        }
        catch
        {
            // An unreadable or malformed archive icon is never fatal to an import.
        }
    }

    /// <summary>Removes an instance's icon when the instance is deleted, so the cache keeps no tile
    /// for an id that no longer exists.</summary>
    public void Remove(string instanceId)
    {
        try
        {
            using var set = Confined();
            set.Remove(Relative(instanceId));
            set.Commit();
        }
        catch
        {
            // A cache file that will not delete is harmless.
        }
    }

    /// <summary>Copies a real imported icon, if one exists, to a copied instance. A missing or
    /// unreadable source icon leaves the copy on the same procedural fallback every new instance
    /// gets; the copy never invents a different picture.</summary>
    public void Copy(string sourceId, string targetId)
    {
        try
        {
            var source = PathFor(sourceId);
            if (!File.Exists(source))
                return;
            // The previous non-overwriting copy left an existing target untouched.
            if (File.Exists(PathFor(targetId)))
                return;
            var bytes = File.ReadAllBytes(source);
            using var set = Confined();
            set.Write(Relative(targetId), bytes);
            set.Commit();
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or PathSafetyException)
        {
            // The icon is a cache; its copy failure must not fail the instance copy.
        }
    }

    private void WriteProcedural(MinecraftInstance instance)
    {
        // The drawing helper owns raster encoding but not confinement, so it renders to a scratch
        // file and the icon itself is committed through the confined set.
        Directory.CreateDirectory(_scratchDirectory);
        var temporary = Path.Combine(
            _scratchDirectory, $"rook-icon-{Guid.NewGuid():N}.png");
        try
        {
            Procedural.WriteIcon(temporary, instance.Id, Brand(instance.Loader?.Uid));
            using var set = Confined();
            set.Write(Relative(instance.Id), File.ReadAllBytes(temporary));
            set.Commit();
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException)
            {
            }
        }
    }

    // Confine one level above the icon directory so a directory swapped for a link is refused by
    // the no-follow parent walk instead of being trusted as the configured root. The parent itself
    // remains the trusted root, exactly as a configured root behind a link always is.
    private string Root()
    {
        var full = Path.GetFullPath(directory);
        return Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(full)) ?? full;
    }

    private string Relative(string instanceId) => Path.GetRelativePath(
            Root(),
            Path.Combine(Path.GetFullPath(directory), FileName(instanceId)))
        .Replace('\\', '/');

    private ConfinedFileSet Confined() => new(Root());

    // Instance ids are canonical slugs by construction. The grammar check is the instance grammar,
    // not the generic path grammar, so ids such as "con" or "con.backup" stay addressable; the file
    // name then falls back to an underscore prefix when Windows would reserve the stem.
    private static string FileName(string instanceId)
    {
        if (!MinecraftInstanceRules.IsSlug(instanceId))
        {
            throw new PathSafetyException(
                $"'{instanceId}' is not a safe instance id for an icon.");
        }
        var name = instanceId + ".png";
        return PathSafety.TryFileStem(name, 128, out _) ? name : "_" + name;
    }

    private static ZipArchiveEntry? FindIcon(ZipArchive archive)
    {
        foreach (var name in IconEntryNames)
        {
            var entry = archive.Entries.FirstOrDefault(e =>
                string.Equals(e.FullName, name, StringComparison.OrdinalIgnoreCase));
            if (entry is not null)
                return entry;
        }

        return null;
    }

    private static void CopyBounded(Stream source, Stream destination, long max)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > max)
                throw new InvalidOperationException("The bundled pack icon exceeds the size cap.");
            destination.Write(buffer, 0, read);
        }
    }

    // The brand colour for a pinned loader uid; vanilla grass for an instance with no loader. Falls
    // through to grass for a loader this surface does not colour, so an unexpected pin still draws.
    private static (byte R, byte G, byte B) Brand(string? loaderUid) => loaderUid switch
    {
        WellKnownUids.Fabric => (0xDB, 0xD0, 0xB4),
        WellKnownUids.Quilt => (0x9E, 0x4B, 0xE8),
        WellKnownUids.Forge => (0x3F, 0x51, 0x74),
        WellKnownUids.NeoForge => (0xF1, 0x6A, 0x2E),
        WellKnownUids.LiteLoader => (0x4C, 0x8C, 0xD6),
        _ => (0x5B, 0x8C, 0x3A),
    };
}
