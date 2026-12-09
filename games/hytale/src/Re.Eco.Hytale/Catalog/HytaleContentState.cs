using System.Text.Json;
using System.Text.Json.Serialization;
using Re.GameKit;

namespace Re.Eco.Hytale;

/// <summary>One managed content entry in an instance's durable lock. The entry is the launcher's
/// own record of what it installed; the archive and `manifest.json` of the mod stay untouched.</summary>
public sealed record HytaleContentEntry(
    string Source,
    string ProjectId,
    string FileId,
    string Name,
    string Version,
    string FileName,
    bool Enabled,
    string Sha256,
    long SizeBytes,
    IReadOnlyList<string> Dependencies,
    DateTimeOffset InstalledAtUtc)
{
    /// <summary>The stable <c>source:project</c> id, or the file name for a local entry.</summary>
    [JsonIgnore]
    public string Key => string.IsNullOrWhiteSpace(Source) || string.IsNullOrWhiteSpace(ProjectId)
        ? FileName
        : $"{Source}:{ProjectId}";
}

/// <summary>The durable per-instance content lock. Schema version 1 is the only shape this
/// launcher writes; a newer or corrupt document reads as empty instead of crashing a command.</summary>
public sealed record HytaleContentLock(
    int SchemaVersion,
    IReadOnlyList<HytaleContentEntry> Entries)
{
    /// <summary>An empty lock at the current schema.</summary>
    public static HytaleContentLock Empty { get; } = new(
        HytaleContentState.SchemaVersion, []);
}

/// <summary>Reads and writes the per-instance content lock at
/// <c>&lt;HytaleState.Root&gt;/content/&lt;instanceId&gt;.json</c>. Missing or corrupt content is
/// an empty lock; every write is atomic.</summary>
public sealed class HytaleContentState(HytaleState state)
{
    /// <summary>The lock schema this launcher writes.</summary>
    public const int SchemaVersion = 1;

    /// <summary>Where all instance locks live.</summary>
    public string Root { get; } = Path.Combine(state.Root, "content");

    /// <summary>Reads one instance lock, returning an empty lock for missing or unreadable
    /// content.</summary>
    public HytaleContentLock Read(string instanceId)
    {
        var path = PathFor(instanceId);
        try
        {
            var document = AtomicFile.ReadJson<HytaleContentLock>(path, AtomicFile.JsonOptions);
            if (document is null || document.SchemaVersion != SchemaVersion)
                return HytaleContentLock.Empty;
            return document with
            {
                Entries = document.Entries ?? [],
            };
        }
        catch (Exception exception) when (
            exception is JsonException or IOException or UnauthorizedAccessException
            or InvalidOperationException)
        {
            return HytaleContentLock.Empty;
        }
    }

    /// <summary>Replaces one instance lock atomically.</summary>
    public void Write(string instanceId, HytaleContentLock document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var path = PathFor(instanceId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AtomicFile.WriteJson(
            path,
            document with { SchemaVersion = SchemaVersion },
            AtomicFile.JsonOptions);
    }

    /// <summary>Resolves the lock path for a safe instance id.</summary>
    internal string PathFor(string instanceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        if (!PathSafety.TryFileStem(instanceId, 128, out var reason))
            throw new HytaleException($"Instance id '{instanceId}' is not path-safe: {reason}.");
        return Path.Combine(Root, instanceId + ".json");
    }
}
