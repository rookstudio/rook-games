using Re.Platform;
using Re.Product;

namespace Re.Eco.Hytale;

/// <summary>The roots and overrides Hytale discovery should inspect. Every path is optional so a
/// test or a deployment can isolate discovery without touching the machine's real data.</summary>
public sealed record HytaleDiscoveryOptions(
    string? Root = null,
    string? GameDirectory = null,
    string? UserDataDirectory = null,
    string? JavaExecutable = null,
    string? Home = null,
    string? XdgDataHome = null,
    string? AppData = null,
    string? LocalAppData = null,
    IPlatformEnvironment? Environment = null);

/// <summary>One Hytale game tree found on this machine, before it is registered as a launcher
/// instance. The record is read-only evidence: the module never installs or updates game files.</summary>
public sealed record HytaleInstallCandidate(
    string Id,
    string Kind,
    string Name,
    string DisplayName,
    string Root,
    string GameDirectory,
    string ClientExecutable,
    string AssetsDirectory,
    string? AssetsArchive,
    string? UserDataDirectory,
    string Branch,
    string? Build,
    string? VersionName,
    string? JavaExecutable,
    string Detail)
{
    /// <summary>Whether the platform's Hytale client executable exists.</summary>
    public bool Installed => File.Exists(ClientExecutable);

    /// <summary>Whether either the extracted client assets or the packed asset archive exist.</summary>
    public bool HasAssets =>
        Directory.Exists(AssetsDirectory)
        || (!string.IsNullOrWhiteSpace(AssetsArchive) && File.Exists(AssetsArchive));
}

/// <summary>Every root discovery searched and every install it found. `Searched` is diagnostic
/// evidence, not an error list: a missing root is a normal machine.</summary>
public sealed record HytaleDiscoveryReport(
    IReadOnlyList<HytaleInstallCandidate> Installations,
    IReadOnlyList<string> Searched,
    string? ExplicitRoot)
{
    /// <summary>The first installed candidate, or the first candidate when none is complete.</summary>
    public HytaleInstallCandidate? Preferred =>
        Installations.FirstOrDefault(item => item.Installed) ?? Installations.FirstOrDefault();

    /// <summary>Whether any discovered tree has a client executable.</summary>
    public bool AnyInstalled => Installations.Any(item => item.Installed);
}

/// <summary>One durable launcher instance: a named offline user-data root over one external Hytale
/// game tree. The module never copies the game payload; only user data it owns lives under the
/// launcher data folder.</summary>
public sealed record HytaleInstance(
    string Id,
    string Name,
    string Kind,
    string GameDirectory,
    string UserDataDirectory,
    bool OwnsUserData,
    string? JavaExecutable,
    string Branch,
    string? Build,
    string? VersionName,
    string Source,
    long PlayedSeconds = 0,
    DateTimeOffset? LastPlayed = null,
    string? Notes = null,
    string? Description = null,
    string? IconPath = null,
    Dictionary<string, string>? Environment = null);

/// <summary>One offline identity: the name and stable UUID passed to the client's offline mode.</summary>
public sealed record HytaleProfile(
    string Id,
    string Name,
    string Uuid,
    DateTimeOffset CreatedAt);

/// <summary>The durable module state. It contains no tokens, passwords or game files. A read
/// composes the same shape from the typed store entities, so callers keep one view.</summary>
public sealed record HytaleStateDocument(
    int SchemaVersion,
    string? SelectedInstanceId,
    string? SelectedProfileId,
    IReadOnlyList<HytaleInstance> Instances,
    IReadOnlyList<HytaleProfile> Profiles);

/// <summary>The complete local snapshot a status page, readiness probe and next-command planner
/// read. It never starts the game or fetches metadata.</summary>
public sealed record HytaleStatus(
    HytaleDiscoveryReport Discovery,
    IReadOnlyList<HytaleInstance> Instances,
    IReadOnlyList<HytaleProfile> Profiles,
    string? SelectedInstanceId,
    string? SelectedProfileId,
    bool Running,
    string Next,
    string? ResolvedJavaExecutable = null,
    IReadOnlyList<PlaySession>? RunningSessions = null)
{
    /// <summary>The selected instance, or the only registered one when the selection is unset.</summary>
    public HytaleInstance? SelectedInstance =>
        Instances.FirstOrDefault(item => item.Id == SelectedInstanceId)
        ?? (Instances.Count == 1 ? Instances[0] : null);

    /// <summary>The selected profile, or the only one when the selection is unset.</summary>
    public HytaleProfile? SelectedProfile =>
        Profiles.FirstOrDefault(item => item.Id == SelectedProfileId)
        ?? (Profiles.Count == 1 ? Profiles[0] : null);

    /// <summary>The selected instance's client executable, or the preferred discovered one.</summary>
    public string? ClientExecutable =>
        SelectedInstance is { } instance
            ? HytaleLayout.ClientExecutable(instance.GameDirectory)
            : Discovery.Preferred?.ClientExecutable;

    /// <summary>Whether the client executable exists.</summary>
    public bool ClientInstalled =>
        !string.IsNullOrWhiteSpace(ClientExecutable) && File.Exists(ClientExecutable);

    /// <summary>The Java executable Play would use, before overriding it for one launch.</summary>
    public string? JavaExecutable =>
        ResolvedJavaExecutable
        ?? SelectedInstance?.JavaExecutable
        ?? Discovery.Preferred?.JavaExecutable;

    /// <summary>Whether that Java executable exists.</summary>
    public bool JavaFound =>
        !string.IsNullOrWhiteSpace(JavaExecutable) && File.Exists(JavaExecutable);

    /// <summary>The live platform session for one instance, when the launcher tracks one.</summary>
    public PlaySession? SessionFor(string? instanceId) =>
        string.IsNullOrWhiteSpace(instanceId)
            ? null
            : RunningSessions?.FirstOrDefault(session => string.Equals(
                session.InstanceId, instanceId, StringComparison.Ordinal));

    /// <summary>Whether one instance is running. A status built without a session list falls back
    /// to the coarse process flag, which is all an older caller can prove.</summary>
    public bool IsInstanceRunning(string? instanceId) =>
        SessionFor(instanceId) is not null || (RunningSessions is null && Running);
}

/// <summary>One installed mod file or folder in an instance's `UserData/Mods`.</summary>
public sealed record HytaleModInfo(
    string File,
    string Title,
    string Id,
    string Version,
    string Kind,
    long? SizeBytes,
    DateTimeOffset? ModifiedAt,
    bool Readable,
    IReadOnlyList<string> Dependencies)
{
    /// <summary>Whether the mod is enabled for the selected instance. Defaults to true so a mod
    /// record read from an older store stays enabled.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>The manifest author, when the mod declares one.</summary>
    public string? Author { get; init; }

    /// <summary>The manifest release channel, when the mod declares one.</summary>
    public string? ReleaseType { get; init; }
}

/// <summary>One local world folder under `UserData/Saves`, with the preview image and the total
/// size a launcher list can show without opening the save.</summary>
public sealed record HytaleWorldInfo(
    string Name,
    string Path,
    DateTimeOffset? LastWrite,
    string? PreviewPath = null,
    long? SizeBytes = null);

/// <summary>What one HyPrism import registered and what it left alone because it already existed
/// or was not an offline identity.</summary>
public sealed record HytaleImportResult(
    int InstancesAdded,
    int InstancesSkipped,
    int ProfilesAdded,
    int ProfilesSkipped,
    IReadOnlyList<string> Roots);

/// <summary>The Hytale-specific failure a command reports instead of a raw I/O exception.</summary>
public class HytaleException : InvalidOperationException
{
    /// <summary>Creates one actionable failure.</summary>
    public HytaleException(string message) : base(message)
    {
    }

    /// <summary>Creates one actionable failure with its cause.</summary>
    public HytaleException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>No instance has the requested id or display name.</summary>
public sealed class HytaleInstanceNotFoundException(string reference)
    : HytaleException(
        $"No Hytale instance '{reference}'. Run: rl hytale instance list");

/// <summary>A new or renamed instance would collide with an existing display name.</summary>
public sealed class HytaleInstanceNameConflictException(string name)
    : HytaleException($"A Hytale instance named '{name}' exists.");

/// <summary>Several instances share the requested display name.</summary>
public sealed class HytaleInstanceAmbiguousException(
    string name,
    IReadOnlyList<string> ids)
    : HytaleException(
        $"Hytale instance name '{name}' is ambiguous; use one of: {string.Join(", ", ids)}");

/// <summary>No offline profile has the requested id or display name.</summary>
public sealed class HytaleProfileNotFoundException(string reference)
    : HytaleException(
        $"No Hytale profile '{reference}'. Run: rl hytale profile list");

/// <summary>A new or renamed profile would collide with an existing display name.</summary>
public sealed class HytaleProfileNameConflictException(string name)
    : HytaleException($"A Hytale profile named '{name}' exists.");

/// <summary>Several offline profiles share the requested display name.</summary>
public sealed class HytaleProfileAmbiguousException(
    string name,
    IReadOnlyList<string> ids)
    : HytaleException(
        $"Hytale profile name '{name}' is ambiguous; use one of: {string.Join(", ", ids)}");
