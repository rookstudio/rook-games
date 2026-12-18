using Re.Eco.Hytale;
using Re.Product;

namespace Re.Module.Hytale;

/// <summary>One discovered Hytale tree as a machine surface reads it.</summary>
public sealed record HytaleInstallView(
    string Id,
    string Kind,
    string DisplayName,
    string GameDirectory,
    string? UserDataDirectory,
    string Branch,
    string? Build,
    string? VersionName,
    bool Installed,
    bool HasAssets,
    string? JavaExecutable,
    string Detail)
{
    internal static HytaleInstallView From(HytaleInstallCandidate candidate) => new(
        candidate.Id,
        candidate.Kind,
        candidate.DisplayName,
        candidate.GameDirectory,
        candidate.UserDataDirectory,
        candidate.Branch,
        candidate.Build,
        candidate.VersionName,
        candidate.Installed,
        candidate.HasAssets,
        candidate.JavaExecutable,
        candidate.Detail);
}

/// <summary>Every install discovery found and every root it searched.</summary>
public sealed record HytaleDiscoveryView(
    IReadOnlyList<HytaleInstallView> Installations,
    IReadOnlyList<string> Searched);

/// <summary>One registered Hytale instance and the local facts a card or detail page shows.</summary>
public sealed record HytaleInstanceView(
    string Id,
    string Name,
    string Kind,
    string Source,
    string GameDirectory,
    string UserDataDirectory,
    bool OwnsUserData,
    string? JavaExecutable,
    string Branch,
    string? Build,
    string? VersionName,
    bool Selected,
    bool Installed,
    int Mods,
    int Worlds,
    long PlayedSeconds,
    DateTimeOffset? LastPlayed,
    string? Notes = null,
    string? Description = null,
    string? IconPath = null,
    IReadOnlyDictionary<string, string>? Environment = null,
    bool Running = false,
    string? SessionId = null,
    DateTimeOffset? SessionStartedAt = null)
{
    internal static HytaleInstanceView From(
        HytaleInstance instance,
        HytaleStateDocument document,
        int mods = 0,
        int worlds = 0,
        PlayInstanceStats? stats = null,
        PlaySession? session = null) => new(
        instance.Id,
        instance.Name,
        instance.Kind,
        instance.Source,
        instance.GameDirectory,
        instance.UserDataDirectory,
        instance.OwnsUserData,
        instance.JavaExecutable,
        instance.Branch,
        instance.Build,
        instance.VersionName,
        string.Equals(instance.Id, document.SelectedInstanceId, StringComparison.Ordinal),
        File.Exists(HytaleLayout.ClientExecutable(instance.GameDirectory)),
        mods,
        worlds,
        stats?.TotalSeconds ?? instance.PlayedSeconds,
        stats?.LastPlayedAt ?? instance.LastPlayed,
        instance.Notes,
        instance.Description,
        instance.IconPath,
        instance.Environment,
        session is not null,
        session?.SessionId,
        session?.StartedAt);
}

/// <summary>The instance listing's typed read.</summary>
public sealed record HytaleInstanceList(IReadOnlyList<HytaleInstanceView> Instances);

/// <summary>One offline identity as a machine surface reads it.</summary>
public sealed record HytaleProfileView(
    string Id,
    string Name,
    string Uuid,
    bool Selected,
    DateTimeOffset CreatedAt)
{
    internal static HytaleProfileView From(HytaleProfile profile, HytaleStateDocument document) =>
        new(
            profile.Id,
            profile.Name,
            profile.Uuid,
            string.Equals(profile.Id, document.SelectedProfileId, StringComparison.Ordinal),
            profile.CreatedAt);
}

/// <summary>The profile listing's typed read.</summary>
public sealed record HytaleProfileList(IReadOnlyList<HytaleProfileView> Profiles);

/// <summary>The stock package one install produced, as a machine surface reads it.</summary>
public sealed record HytaleInstallResultView(
    string Version,
    string Patchline,
    string GameDirectory,
    string ClientExecutable,
    bool HasAssets,
    string ArchivePath,
    long ArchiveBytes,
    string? Mirror = null,
    IReadOnlyList<string>? Skipped = null)
{
    /// <summary>The exact command that continues after an install refusal or success.</summary>
    public string? Next { get; init; }
}

/// <summary>One user-managed mirror as a machine surface reads it.</summary>
public sealed record HytaleMirrorView(
    string Id,
    string Name,
    string Source,
    DateTimeOffset AddedAt)
{
    internal static HytaleMirrorView From(HytaleMirror mirror) => new(
        mirror.Id,
        mirror.Name,
        mirror.Source,
        mirror.AddedAt);
}

/// <summary>The user-managed mirror listing.</summary>
public sealed record HytaleMirrorList(IReadOnlyList<HytaleMirrorView> Mirrors);

/// <summary>One mirror's measured latency and sample throughput.</summary>
public sealed record HytaleMirrorSpeedView(
    string Id,
    string Name,
    bool Available,
    long PingMilliseconds,
    double? MegabytesPerSecond,
    string? Error,
    DateTimeOffset TestedAt);

/// <summary>The mirror speed results.</summary>
public sealed record HytaleMirrorSpeedList(IReadOnlyList<HytaleMirrorSpeedView> Mirrors)
{
    /// <summary>The exact command that continues after a refusal.</summary>
    public string? Next { get; init; }
}

/// <summary>One removed mirror.</summary>
public sealed record HytaleMirrorRemoveView(string MirrorId, bool Removed);

/// <summary>The complete local Hytale snapshot: discovery, instances, offline profiles, runtime,
/// process state and the next command.</summary>
public sealed record HytaleStatusView(
    HytaleDiscoveryView Discovery,
    IReadOnlyList<HytaleInstanceView> Instances,
    IReadOnlyList<HytaleProfileView> Profiles,
    string? SelectedInstanceId,
    string? SelectedProfileId,
    string? ClientExecutable,
    bool ClientInstalled,
    string? JavaExecutable,
    bool JavaFound,
    bool Running,
    string Next);

/// <summary>The result of registering the first instance and profile.</summary>
public sealed record HytaleSetupView(
    string InstanceId,
    string ProfileId,
    string GameDirectory,
    string UserDataDirectory,
    string? JavaExecutable,
    string Next);

/// <summary>A supervised offline launch, previewed or started.</summary>
public sealed record HytalePlayView(
    string InstanceId,
    string ProfileId,
    bool Preview,
    bool Started,
    int? ExitCode,
    string Launch,
    bool Online = false,
    string? AccountId = null,
    string? SessionId = null,
    bool Detached = false)
{
    /// <summary>Non-fatal warnings from the launch gate or workflow.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>The exact command that continues the launch workflow, when one is known.</summary>
    public string? Next { get; init; }

    /// <summary>The launch failure message, when the process or workflow did not succeed.</summary>
    public string? Error { get; init; }

    /// <summary>The captured process diagnostics, when the launch produced any.</summary>
    public string? Diagnostics { get; init; }
}

/// <summary>The typed payload of one Hytale log follow until interrupted.</summary>
public sealed record HytaleLogFollowView(string? Instance, bool Stopped);

/// <summary>The mods of one instance.</summary>
public sealed record HytaleModList(string InstanceId, IReadOnlyList<HytaleModInfo> Mods);

/// <summary>The typed payload for one catalog project's published files.</summary>
public sealed record HytaleCatalogFileList(
    string Project,
    IReadOnlyList<HytaleCatalogFile> Files);

/// <summary>The typed result of enabling or disabling managed mods.</summary>
public sealed record HytaleModsToggleView(
    string InstanceId,
    bool Enabled,
    IReadOnlyList<HytaleInstalledMod> Mods);

/// <summary>The local worlds of one instance.</summary>
public sealed record HytaleWorldList(string InstanceId, IReadOnlyList<HytaleWorldInfo> Worlds);

/// <summary>What one HyPrism import registered.</summary>
public sealed record HytaleImportView(
    int InstancesAdded,
    int InstancesSkipped,
    int ProfilesAdded,
    int ProfilesSkipped,
    IReadOnlyList<string> Roots);

/// <summary>The Java runtime one instance would use.</summary>
public sealed record HytaleJavaView(
    string InstanceId,
    string? JavaExecutable,
    bool Exists,
    bool Compatible,
    int? Major,
    string? Detail);

/// <summary>The local evidence a doctor page shows for one instance.</summary>
public sealed record HytaleDoctorView(
    HytaleDiscoveryView Discovery,
    IReadOnlyList<HytaleInstanceView> Instances,
    IReadOnlyList<HytaleProfileView> Profiles,
    string? SelectedInstanceId,
    string? SelectedProfileId,
    bool ClientInstalled,
    bool AssetsPresent,
    string? JavaExecutable,
    bool JavaFound,
    bool JavaCompatible,
    int? JavaMajor,
    bool Running,
    string Next);
