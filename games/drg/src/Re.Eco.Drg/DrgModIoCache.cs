using System.Globalization;
using System.Text.Json;
using Re.GameKit;

namespace Re.Eco.Drg;

/// <summary>Maps a mod.io mod/file id pair to the content-addressed pak it produced, so re-adding
/// or updating to the same published file does not download it again. The cache is rebuildable and
/// best effort: a missing or malformed file behaves as an empty cache.</summary>
internal sealed class DrgModIoCache
{
    private readonly string _path;
    private readonly string? _root;
    private readonly Dictionary<string, Entry> _entries;

    private DrgModIoCache(string path, string? root, Dictionary<string, Entry> entries)
    {
        _path = path;
        _root = root;
        _entries = entries;
    }

    /// <summary>Loads the cache beside the download scratch space. <paramref name="root"/> is the
    /// launcher root a write is anchored at; without it the cache directory's parent is used.</summary>
    public static DrgModIoCache Load(string path, string? root = null)
    {
        try
        {
            if (!File.Exists(path))
                return new DrgModIoCache(path, root, []);
            var entries = AtomicFile.ReadJson<Dictionary<string, Entry>>(path) ?? [];
            return new DrgModIoCache(path, root, entries);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or JsonException)
        {
            return new DrgModIoCache(path, root, []);
        }
    }

    /// <summary>The recorded pak for one mod.io file, or null when it is absent or malformed.</summary>
    public Entry? Find(long modId, long fileId) =>
        _entries.TryGetValue(Key(modId, fileId), out var entry) && IsValid(entry)
            ? entry
            : null;

    /// <summary>Records the pak a mod.io file produced. A write failure leaves the cache usable
    /// for this process but is not allowed to fail the add or update.</summary>
    public void Record(DrgModIoFile file, string sha256, long size)
    {
        _entries[Key(file.ModId, file.FileId)] = new Entry(sha256, size, file.Md5);
        Save();
    }

    /// <summary>Drops entries whose pak is no longer in the library. Returns the removed count.</summary>
    public int Prune(IReadOnlySet<string> liveShas)
    {
        var stale = _entries
            .Where(pair => !IsValid(pair.Value) || !liveShas.Contains(pair.Value.Sha256))
            .Select(pair => pair.Key)
            .ToArray();
        foreach (var key in stale)
            _entries.Remove(key);
        if (stale.Length > 0)
            Save();
        return stale.Length;
    }

    private void Save()
    {
        try
        {
            var directory = Path.GetDirectoryName(_path);
            var root = _root
                ?? (string.IsNullOrEmpty(directory) ? null : Path.GetDirectoryName(directory))
                ?? directory;
            if (string.IsNullOrEmpty(root))
                return;
            DrgConfinement.WriteFile(
                root,
                DrgConfinement.Relative(root!, _path),
                JsonSerializer.SerializeToUtf8Bytes(_entries));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The downloaded content is already in the library; the cache is an optimization.
        }
    }

    private static bool IsValid(Entry entry) =>
        entry.Sha256 is { Length: 64 } hash
        && hash.All(char.IsAsciiHexDigit)
        && entry.Size > 0;

    private static string Key(long modId, long fileId) =>
        modId.ToString(CultureInfo.InvariantCulture) + "/"
        + fileId.ToString(CultureInfo.InvariantCulture);

    /// <summary>One cached file-to-pak mapping.</summary>
    public sealed record Entry(string Sha256, long Size, string? Md5);
}
