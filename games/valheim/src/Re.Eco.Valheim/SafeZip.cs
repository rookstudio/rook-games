using Re.GameKit;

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
    /// <summary>Reads every entry through the shared archive policy. Unsafe names, links and
    /// limits surface as <see cref="InvalidDataException"/>, the type the loader already reports.</summary>
    internal static IReadOnlyList<SafeZipEntry> Read(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        try
        {
            return Archives.ReadAll(bytes)
                .Select(entry => new SafeZipEntry(
                    entry.Path,
                    entry.IsDirectory,
                    entry.Content,
                    entry.UnixMode))
                .ToArray();
        }
        catch (Exception exception) when (exception is PathSafetyException
            or ArchiveLimitException)
        {
            throw new InvalidDataException(exception.Message, exception);
        }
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
}
