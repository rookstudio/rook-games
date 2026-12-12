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
    DateTimeOffset InstalledAtUtc,
    string? Author = null,
    string? ReleaseType = null)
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

/// <summary>Whether a content lock can be trusted as intent. Missing is an empty intent; Corrupt
/// and Unsupported must never be interpreted as "remove everything".</summary>
public enum HytaleContentLockStatus
{
    Missing,
    Valid,
    Corrupt,
    Unsupported,
}

/// <summary>Reads and writes the per-instance content lock at
/// <c>&lt;HytaleState.Root&gt;/content/&lt;instanceId&gt;.json</c>. Missing content reads as an
/// empty lock; corrupt or newer content is reported with a status a mutation must honor. Every
/// write is atomic and refuses to replace a corrupt or newer lock.</summary>
public sealed class HytaleContentState(HytaleState state)
{
    /// <summary>The lock schema this launcher writes.</summary>
    public const int SchemaVersion = 1;

    /// <summary>Where all instance locks live.</summary>
    public string Root { get; } = Path.Combine(state.Root, "content");

    /// <summary>Reads one instance lock, returning an empty lock for missing or unreadable
    /// content.</summary>
    public HytaleContentLock Read(string instanceId) =>
        ReadWithStatus(instanceId).Lock;

    /// <summary>Reads one instance lock with the status an apply policy needs. A missing lock is
    /// empty; corrupt or newer-schema content is evidence, never an empty intent.</summary>
    public (HytaleContentLock Lock, HytaleContentLockStatus Status, string? Detail)
        ReadWithStatus(string instanceId)
    {
        var path = PathFor(instanceId);
        if (!File.Exists(path))
            return (HytaleContentLock.Empty, HytaleContentLockStatus.Missing, null);
        try
        {
            var document = AtomicFile.ReadJson<HytaleContentLock>(path, AtomicFile.JsonOptions);
            if (document is null)
            {
                return (HytaleContentLock.Empty, HytaleContentLockStatus.Corrupt,
                    $"The content lock '{path}' is empty.");
            }
            if (document.SchemaVersion != SchemaVersion)
            {
                return (HytaleContentLock.Empty, HytaleContentLockStatus.Unsupported,
                    $"The content lock '{path}' has schema {document.SchemaVersion}; "
                    + $"this launcher writes schema {SchemaVersion}.");
            }
            return (document with { Entries = document.Entries ?? [] },
                HytaleContentLockStatus.Valid, null);
        }
        catch (Exception exception) when (
            exception is JsonException or IOException or UnauthorizedAccessException
            or InvalidOperationException)
        {
            return (HytaleContentLock.Empty, HytaleContentLockStatus.Corrupt,
                $"The content lock '{path}' cannot be read: {exception.Message}");
        }
    }

    /// <summary>Replaces one instance lock atomically. A missing lock is written; a corrupt or
    /// newer lock is refused because an empty read would erase the intent it records.</summary>
    public void Write(string instanceId, HytaleContentLock document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var status = ReadWithStatus(instanceId);
        if (status.Status is HytaleContentLockStatus.Corrupt
            or HytaleContentLockStatus.Unsupported)
        {
            throw new HytaleException(status.Detail
                ?? "The content lock cannot be overwritten.");
        }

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
