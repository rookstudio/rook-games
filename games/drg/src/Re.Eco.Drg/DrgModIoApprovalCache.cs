using System.Globalization;
using System.Text.Json;
using Re.GameKit;

namespace Re.Eco.Drg;

/// <summary>Isolated provider cache of the published approval category normalized from mod.io
/// tags, keyed by mod id. It exists so an explicit catalogue check can project badges for legacy
/// profile entries without rewriting their profile document and without a network read during
/// profile listing. It is rebuildable and best effort: a missing or malformed cache behaves as
/// empty; a write failure leaves the cache usable for this process.</summary>
internal sealed class DrgModIoApprovalCache
{
    /// <summary>The cache file name under the launcher cache root.</summary>
    public const string FileName = "modio-approval.json";

    private readonly string _path;
    private readonly string? _root;
    private readonly Dictionary<string, string> _entries;

    private DrgModIoApprovalCache(string path, string? root, Dictionary<string, string> entries)
    {
        _path = path;
        _root = root;
        _entries = entries;
    }

    /// <summary>Opens the approval cache beside DRG's other provider caches.</summary>
    public static DrgModIoApprovalCache Load(DrgLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return Load(Path.Combine(layout.CacheRoot, FileName), layout.LauncherRoot);
    }

    /// <summary>Loads one cache file anchored at <paramref name="root"/>.</summary>
    public static DrgModIoApprovalCache Load(string path, string? root)
    {
        try
        {
            if (!File.Exists(path))
                return new DrgModIoApprovalCache(path, root, []);
            var entries = AtomicFile.ReadJson<Dictionary<string, string>>(path) ?? [];
            return new DrgModIoApprovalCache(path, root, entries);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or JsonException)
        {
            return new DrgModIoApprovalCache(path, root, []);
        }
    }

    /// <summary>The recorded normalized approval for one mod id, or Unknown when absent.</summary>
    public DrgModApproval Find(long modId) =>
        TryFind(modId, out var approval) ? approval : DrgModApproval.Unknown;

    /// <summary>Reads the recorded approval when the cache has an entry, including an explicitly
    /// recorded Unknown. A missing entry returns false so the caller can fall back to the profile.</summary>
    public bool TryFind(long modId, out DrgModApproval approval)
    {
        if (_entries.TryGetValue(Key(modId), out var token))
        {
            approval = DrgModApprovalTags.Parse(token);
            return true;
        }
        approval = DrgModApproval.Unknown;
        return false;
    }

    /// <summary>Records one observed approval category. Returns true when the stored value changed.
    /// The write is best effort and never fails the caller that already fetched content.</summary>
    public bool Record(long modId, DrgModApproval approval)
    {
        var key = Key(modId);
        var token = DrgModApprovalTags.Token(approval);
        if (_entries.TryGetValue(key, out var current) && string.Equals(current, token, StringComparison.Ordinal))
            return false;
        _entries[key] = token;
        return true;
    }

    /// <summary>Records several observed approval categories with one saved write. Returns the
    /// number of entries whose stored token changed.</summary>
    public int Record(IEnumerable<(long ModId, DrgModApproval Approval)> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var changed = 0;
        foreach (var (modId, approval) in values)
        {
            if (Record(modId, approval))
                changed++;
        }
        if (changed > 0)
            Save();
        return changed;
    }

    /// <summary>Persists the cache; a failed write is ignored because the profile and library stay
    /// authoritative.</summary>
    public void Save()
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
                DrgConfinement.Relative(root, _path),
                JsonSerializer.SerializeToUtf8Bytes(_entries));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The downloaded content and signed profile state are already durable; this cache is
            // only an optimization for projecting legacy badges.
        }
    }

    private static string Key(long modId) =>
        modId.ToString(CultureInfo.InvariantCulture);
}
