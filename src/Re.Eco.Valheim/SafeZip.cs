using System.IO.Compression;

namespace Re.Eco.Valheim;

/// <summary>One archive entry after normalization and safety checks. Symlinks and paths that could
/// escape the destination are rejected while reading, so extraction has no traversal branch.</summary>
internal sealed record SafeZipEntry(
    string Path,
    bool IsDirectory,
    byte[] Content,
    int UnixMode);

/// <summary>Reads zip archives into validated entries before anything touches the filesystem.</summary>
internal static class SafeZip
{
    private const int SymbolicLinkMode = 0xA000;

    /// <summary>Reads every entry, rejecting absolute paths, parent traversal and symlinks.</summary>
    internal static IReadOnlyList<SafeZipEntry> Read(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        using var stream = new MemoryStream(bytes, writable: false);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var entries = new List<SafeZipEntry>();
        foreach (var entry in archive.Entries)
        {
            var path = entry.FullName.Replace('\\', '/');
            if (string.IsNullOrWhiteSpace(path))
                continue;
            if (!ValheimFiles.IsSafeRelative(path))
            {
                throw new InvalidDataException(
                    $"The archive contains unsafe path '{entry.FullName}'.");
            }
            var mode = (entry.ExternalAttributes >> 16) & 0xFFFF;
            if ((mode & 0xF000) == SymbolicLinkMode)
            {
                throw new InvalidDataException(
                    $"The archive contains symbolic link '{entry.FullName}'.");
            }
            var directory = path.EndsWith('/') || string.IsNullOrEmpty(entry.Name);
            entries.Add(new SafeZipEntry(
                path.TrimEnd('/'),
                directory,
                directory ? [] : ReadEntry(entry),
                mode));
        }
        return entries;
    }

    /// <summary>Strips a wrapper prefix from the entries under it, leaving other entries
    /// untouched. Thunderstore packs mix wrapper content with root documentation.</summary>
    internal static IReadOnlyList<SafeZipEntry> StripPrefix(
        IReadOnlyList<SafeZipEntry> entries,
        string wrapper)
    {
        var prefix = wrapper.TrimEnd('/') + "/";
        return entries
            .Where(entry => !string.Equals(entry.Path, wrapper.TrimEnd('/'), StringComparison.Ordinal))
            .Select(entry => entry.Path.StartsWith(prefix, StringComparison.Ordinal)
                ? entry with { Path = entry.Path[prefix.Length..] }
                : entry)
            .Where(entry => entry.Path.Length > 0)
            .ToArray();
    }

    /// <summary>Strips one known wrapper directory when every entry sits under it.</summary>
    internal static IReadOnlyList<SafeZipEntry> StripWrapper(
        IReadOnlyList<SafeZipEntry> entries,
        string wrapper)
    {
        var prefix = wrapper.TrimEnd('/') + "/";
        if (entries.Count == 0 || !entries.All(entry => entry.Path.StartsWith(
                prefix, StringComparison.Ordinal)))
        {
            return entries;
        }
        return entries
            .Select(entry => entry with { Path = entry.Path[prefix.Length..] })
            .Where(entry => entry.Path.Length > 0)
            .ToArray();
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry)
    {
        using var input = entry.Open();
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }
}
