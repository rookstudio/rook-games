using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Re.GameKit;

namespace Re.Eco.Minecraft.Worlds;

/// <summary>One world under an instance's <c>saves</c> directory, as a surface lists it.</summary>
internal sealed record MinecraftWorld(
    string Name,
    string Path,
    WorldLevelData? Level,
    string? ReadError,
    long SizeBytes,
    DateTimeOffset ModifiedUtc)
{
    /// <summary>The world's own display name, or its directory name when level.dat is unreadable.</summary>
    public string DisplayName => Level?.LevelName ?? Name;

    /// <summary>A stable sort key: the game's last-played stamp when readable, the directory's
    /// modification time otherwise.</summary>
    public long SortKey => Level?.LastPlayedMillis ?? ModifiedUtc.ToUnixTimeMilliseconds();
}

/// <summary>What an export wrote, in numbers a surface can show without re-reading the archive.</summary>
internal sealed record WorldArchiveResult(string File, string World, int Files, long Bytes, int SkippedLinks);

/// <summary>A world imported from an archive and moved into the instance's saves directory.</summary>
internal sealed record ImportedWorld(string Name, string Path, string SourceArchive);

/// <summary>A copy of one directory tree, with symlinks deliberately skipped rather than followed.</summary>
internal sealed record DirectoryCopyResult(long Files, long Bytes, int SkippedLinks);

/// <summary>A portable archive operation refused with a stable machine token a surface can map.</summary>
internal sealed class WorldArchiveException(string code, string message) : IOException(message)
{
    public string Code { get; } = code;
}

/// <summary>The stateless filesystem side of Minecraft worlds: list, inspect, export, import, copy
/// and delete a world under a caller-provided saves root. It never resolves an instance or a
/// workspace itself, so the same code is driven by a product command and by a test with a temp
/// directory, and every path is confined with the kit's shared safety rules.</summary>
internal static class MinecraftWorlds
{
    private const long MaxImportBytes = 64L * 1024 * 1024 * 1024;
    private const int MaxImportEntries = 1_000_000;

    /// <summary>Lists every world directory, newest last-played first. A directory without a
    /// readable level.dat is still a row: a damaged world is something a person needs to see, not
    /// something a listing silently hides.</summary>
    public static IReadOnlyList<MinecraftWorld> List(string savesRoot, bool includeSize = true)
    {
        if (!Directory.Exists(savesRoot))
            return [];

        var worlds = new List<MinecraftWorld>();
        foreach (var directory in Directory.EnumerateDirectories(savesRoot))
        {
            var name = Path.GetFileName(directory);
            if (name.StartsWith(".", StringComparison.Ordinal))
                continue;
            worlds.Add(Inspect(directory, name, includeSize));
        }

        return worlds
            .OrderByDescending(world => world.SortKey)
            .ThenBy(world => world.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Finds one world by its exact directory name, or returns null.</summary>
    public static MinecraftWorld? Find(string savesRoot, string name)
    {
        var path = WorldPath(savesRoot, name);
        return Directory.Exists(path) ? Inspect(path, name, includeSize: true) : null;
    }

    /// <summary>The confined path of a world directory. A name that would escape the saves root or
    /// carry a separator is refused before any file is touched.</summary>
    public static string WorldPath(string savesRoot, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(savesRoot);
        PathSafety.FileStem(name, 255);
        return PathSafety.CombineWithin(savesRoot, name);
    }

    /// <summary>A directory name safe for a new world: the level's own name when it has one, with
    /// characters no common filesystem accepts folded to a dash. The result is always a single
    /// non-empty component and never a dot segment.</summary>
    public static string DirectoryName(string preferred, string fallback)
    {
        var value = string.IsNullOrWhiteSpace(preferred) ? fallback : preferred.Trim();
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            builder.Append(character is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>'
                or '|' or '\0' || char.IsControl(character)
                ? '-'
                : character);
        }
        var folded = builder.ToString().Trim();
        if (folded.Length == 0 || folded is "." or "..")
            folded = "world";
        if (folded.Length > 128)
            folded = folded[..128].Trim();
        return folded.Length == 0 ? "world" : folded;
    }

    /// <summary>Exports one world as a deterministic zip whose entries are rooted at the world's
    /// directory name, so an import (here or in another launcher) sees one complete world. The
    /// archive is written to a sibling temp file and renamed only after the zip closes; an existing
    /// destination is refused rather than overwritten.</summary>
    public static async Task<WorldArchiveResult> ExportAsync(
        MinecraftWorld world,
        string destination,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        var target = Path.GetFullPath(destination);
        // The archive is built beside its destination. If the destination lives inside the world,
        // the enumerator below would find the growing temporary zip and copy it into itself until
        // the disk fills, so the destination is refused before even that temporary is created.
        if (PathSafety.IsWithin(world.Path, target))
            throw new WorldArchiveException(
                "world.export.inside",
                $"'{target}' is inside world '{world.Name}'; export to a path outside the world directory.");
        if (File.Exists(target))
            throw new WorldArchiveException(
                "world.export.exists",
                $"'{target}' already exists; choose a new export path.");
        var parent = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        var temp = target + ".tmp-" + Guid.NewGuid().ToString("N");
        var files = 0;
        var bytes = 0L;
        var skipped = 0;
        try
        {
            await using (var stream = new FileStream(
                temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false))
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                    ReturnSpecialDirectories = false,
                };
                foreach (var file in Directory.EnumerateFiles(world.Path, "*", options))
                {
                    ct.ThrowIfCancellationRequested();
                    if (string.Equals(file, temp, StringComparison.Ordinal)
                        || string.Equals(file, target, StringComparison.Ordinal))
                        continue;
                    var relative = Path.GetRelativePath(world.Path, file).Replace('\\', '/');
                    if (!PathSafety.TryRelative(relative, out var safe))
                    {
                        skipped++;
                        continue;
                    }
                    var entryName = $"{world.Name}/{safe}";
                    var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                    entry.LastWriteTime = File.GetLastWriteTimeUtc(file);
                    await using var source = new FileStream(
                        file, FileMode.Open, FileAccess.Read, FileShare.Read);
                    await using var destinationStream = entry.Open();
                    await source.CopyToAsync(destinationStream, ct).ConfigureAwait(false);
                    files++;
                    bytes += source.Length;
                }
            }

            if (files == 0)
                throw new IOException(
                    $"World '{world.Name}' has no regular files to export.");
            File.Move(temp, target);
            return new WorldArchiveResult(target, world.Name, files, bytes, skipped);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    /// <summary>Imports a world archive into <paramref name="savesRoot"/>. The archive may carry a
    /// single top-level world directory (what this launcher exports) or the world's files at its
    /// root (what a hand-made zip often has). Extraction is confined and bounded by the kit's
    /// archive reader; the world is renamed into place only after level.dat is found, and an
    /// existing destination is never overwritten.</summary>
    public static async Task<ImportedWorld> ImportAsync(
        string archivePath,
        string savesRoot,
        string? name = null,
        CancellationToken ct = default,
        string? archiveName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(savesRoot);
        if (!File.Exists(archivePath))
            throw new FileNotFoundException("The world archive does not exist.", archivePath);
        Directory.CreateDirectory(savesRoot);

        var staging = Path.Combine(savesRoot, $".import-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            await Archives.ExtractAsync(
                archivePath,
                staging,
                new ArchiveLimits
                {
                    MaxEntries = MaxImportEntries,
                    MaxEntryBytes = MaxImportBytes,
                    MaxTotalBytes = MaxImportBytes,
                    RejectLinks = true,
                },
                ct: ct).ConfigureAwait(false);

            var root = FindWorldRoot(staging, out var levelDat)
                ?? throw new InvalidDataException(
                    "The archive has no level.dat at its root or inside one top-level world directory.");
            var readable = WorldNbt.TryRead(levelDat, out var data, out _);
            var preferred = name;
            if (string.IsNullOrWhiteSpace(preferred))
                preferred = readable ? data?.LevelName : null;
            var fallbackName = Path.GetFileNameWithoutExtension(archiveName ?? archivePath);
            if (string.IsNullOrWhiteSpace(preferred))
                preferred = fallbackName;
            var directoryName = DirectoryName(preferred, fallbackName);
            var target = WorldPath(savesRoot, directoryName);
            if (Directory.Exists(target) || File.Exists(target))
                throw new IOException(
                    $"A world named '{directoryName}' already exists; choose --name or delete it first.");

            if (string.Equals(root, staging, StringComparison.Ordinal))
            {
                Directory.Move(staging, target);
            }
            else
            {
                Directory.Move(root, target);
                TryDelete(staging);
            }
            return new ImportedWorld(directoryName, target, Path.GetFullPath(archivePath));
        }
        catch
        {
            TryDelete(staging);
            throw;
        }
    }

    /// <summary>Copies one world tree into a new directory, preserving files and rejecting
    /// symlinked entries instead of following them out of the world.</summary>
    public static async Task<DirectoryCopyResult> CopyAsync(
        string source,
        string destination,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException($"World directory '{source}' does not exist.");
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException($"'{destination}' already exists.");

        Directory.CreateDirectory(destination);
        var counters = new CopyCounters();
        await CopyTreeAsync(source, destination, counters, ct).ConfigureAwait(false);
        return new DirectoryCopyResult(counters.Files, counters.Bytes, counters.SkippedLinks);
    }

    private static async Task CopyTreeAsync(
        string source,
        string destination,
        CopyCounters counters,
        CancellationToken ct)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            ct.ThrowIfCancellationRequested();
            if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
            {
                counters.SkippedLinks++;
                continue;
            }
            var name = Path.GetFileName(entry);
            var target = Path.Combine(destination, name);
            if (Directory.Exists(entry))
            {
                Directory.CreateDirectory(target);
                await CopyTreeAsync(entry, target, counters, ct).ConfigureAwait(false);
                continue;
            }
            await using var input = new FileStream(
                entry, FileMode.Open, FileAccess.Read, FileShare.Read);
            await using var output = new FileStream(
                target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await input.CopyToAsync(output, ct).ConfigureAwait(false);
            counters.Files++;
            counters.Bytes += input.Length;
        }
    }

    private sealed class CopyCounters
    {
        public long Files { get; set; }
        public long Bytes { get; set; }
        public int SkippedLinks { get; set; }
    }

    /// <summary>Deletes one world directory, refusing the saves root itself and never traversing a
    /// symlink (a link is removed; what it points at is not).</summary>
    public static void Delete(string savesRoot, string name)
    {
        var path = WorldPath(savesRoot, name);
        if (!Directory.Exists(path))
            throw new DirectoryNotFoundException($"World '{name}' does not exist.");
        if (string.Equals(
            Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(savesRoot).TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.Ordinal))
            throw new InvalidOperationException("Refusing to delete the saves root itself.");
        DeleteTree(path);
    }

    /// <summary>Deletes a directory recursively without ever following a reparse point.</summary>
    public static void DeleteTree(string path)
    {
        if (!Directory.Exists(path))
        {
            TryDelete(path);
            return;
        }
        foreach (var entry in Directory.EnumerateFileSystemEntries(path))
        {
            if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
            {
                TryDelete(entry);
                continue;
            }
            if (Directory.Exists(entry))
                DeleteTree(entry);
            else
                TryDelete(entry);
        }
        Directory.Delete(path);
    }

    private static MinecraftWorld Inspect(string path, string name, bool includeSize)
    {
        var levelDat = Path.Combine(path, "level.dat");
        WorldLevelData? level = null;
        string? error = null;
        if (File.Exists(levelDat))
            WorldNbt.TryRead(levelDat, out level, out error);
        else
            error = "level.dat is missing";

        return new MinecraftWorld(
            name,
            path,
            level,
            error,
            includeSize ? DirectorySize(path) : 0,
            LastWrite(path, levelDat));
    }

    private static DateTimeOffset LastWrite(string path, string levelDat)
    {
        try
        {
            return new DateTimeOffset(
                File.Exists(levelDat) ? File.GetLastWriteTimeUtc(levelDat) : Directory.GetLastWriteTimeUtc(path),
                TimeSpan.Zero);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return DateTimeOffset.UnixEpoch;
        }
    }

    private static long DirectorySize(string path)
    {
        long size = 0;
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                ReturnSpecialDirectories = false,
            };
            foreach (var file in Directory.EnumerateFiles(path, "*", options))
            {
                try
                {
                    size += new FileInfo(file).Length;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // A file that disappears mid-scan contributes what it can; a listing never fails
                    // because one world changed under it.
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
        return size;
    }

    private static string? FindWorldRoot(string staging, out string levelDat)
    {
        var rootLevel = Path.Combine(staging, "level.dat");
        if (File.Exists(rootLevel))
        {
            levelDat = rootLevel;
            return staging;
        }

        var candidates = Directory.EnumerateDirectories(staging)
            .Where(directory => File.Exists(Path.Combine(directory, "level.dat")))
            .ToArray();
        if (candidates.Length == 1)
        {
            levelDat = Path.Combine(candidates[0], "level.dat");
            return candidates[0];
        }

        levelDat = string.Empty;
        return null;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                Directory.Delete(path, recursive: true);
            else
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
