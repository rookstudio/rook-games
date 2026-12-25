using System.Text.Json.Serialization;
using Re.Steam;

namespace Re.Eco.Drg;

/// <summary>The Steam app and local pak as the status surface reads them.</summary>
public sealed record DrgAppState(
    bool Installed,
    string? InstallDirectory,
    string? Executable,
    string? MainPak,
    bool MainPakPresent,
    string Runtime,
    string InstallState,
    string? BuildId,
    DateTimeOffset? UpdatedAt,
    int StateFlags)
{
    /// <summary>DLC app ids Steam records in this app's <c>InstalledDepots</c>. The game has
    /// cosmetic DLC with no local content folder to reconcile, so this is evidence, not a health
    /// verdict.</summary>
    public IReadOnlyList<uint> DlcAppIds { get; init; } = [];

    /// <summary>The depots this app consumes from another app, such as a redistributable.</summary>
    public IReadOnlyList<SteamSharedDepot> SharedDepots { get; init; } = [];
}

/// <summary>How the installed <c>mods_P.pak</c> relates to the active profile.</summary>
public enum DrgIntegrationKind
{
    /// <summary>No <c>mods_P.pak</c> is present.</summary>
    None,

    /// <summary>A Rook-built pak matches the active profile and its enabled mods.</summary>
    Current,

    /// <summary>A Rook-built pak exists but the active profile or its mods changed.</summary>
    Stale,

    /// <summary>A pak exists without a Rook marker; another integrator owns it.</summary>
    Foreign,

    /// <summary>A Rook marker exists but the pak cannot be read.</summary>
    Invalid,
}

/// <summary>The integration marker plus the local file facts around it.</summary>
public sealed record DrgIntegrationState(
    DrgIntegrationKind Kind,
    string? Path,
    long? Size,
    string? Sha256,
    string? Profile,
    int ModCount,
    IReadOnlyList<string> Mods,
    DateTimeOffset? CreatedAt,
    string? Detail)
{
    /// <summary>Whether a pak is installed at all.</summary>
    public bool Installed => Kind is not DrgIntegrationKind.None;

    /// <summary>Whether the installed pak is the one the active profile would build now.</summary>
    public bool IsCurrent => Kind is DrgIntegrationKind.Current;
}

/// <summary>The read-only integration state keyed by the pak timestamp, active profile digest and
/// provider identity. Status reads reuse it; write paths never do.</summary>
internal sealed record DrgIntegrationStateCache(
    int Schema,
    string Key,
    DrgIntegrationState State);

/// <summary>One installed profile entry.</summary>
public sealed record DrgProfileMod(
    string Name,
    bool Enabled,
    string Sha256,
    long Size,
    string Source,
    string? Url,
    string PakVersion,
    string MountPoint,
    IReadOnlyList<string> InitSpacerig,
    IReadOnlyList<string> InitCave,
    DateTimeOffset AddedAt,
    long? ModIoModId = null,
    long? ModIoFileId = null,
    string? ModIoVersion = null,
    IReadOnlyList<long>? ModIoDependencies = null,
    string? ModIoApproval = null,
    string? ModIoNameId = null,
    string? ModIoAuthor = null,
    long? ModIoDownloads = null,
    string? ModIoDescription = null,
    string? ModIoProjectUrl = null)
{
    /// <summary>The library file name, derived from the content hash.</summary>
    [JsonIgnore]
    public string FileName => Sha256 + ".pak";

    /// <summary>True when this entry came from a mod.io catalogue link.</summary>
    [JsonIgnore]
    public bool IsModIo => ModIoModId is not null;

    /// <summary>Declared mod.io dependencies, never null.</summary>
    [JsonIgnore]
    public IReadOnlyList<long> Dependencies => ModIoDependencies ?? [];

    /// <summary>The persisted approval category normalized from mod.io tags, or Unknown when the
    /// entry predates approval metadata or no category was published.</summary>
    [JsonIgnore]
    public DrgModApproval Approval => DrgModApprovalTags.Parse(ModIoApproval);
}

/// <summary>The durable document for one named mod profile.</summary>
public sealed record DrgProfileDocument(
    string Name,
    int SchemaVersion,
    DateTimeOffset CreatedAt,
    List<DrgProfileMod> Mods)
{
    /// <summary>The current document schema.</summary>
    public const int CurrentSchema = 1;

    /// <summary>User-facing label; the directory name remains the integration and sharing key.</summary>
    public string? DisplayName { get; init; }
}

/// <summary>A profile as listed to a person.</summary>
public sealed record DrgProfileSummary(
    string Name,
    bool Active,
    int Mods,
    int Enabled,
    string Root)
{
    /// <summary>Whether the profile document parsed and validated. A false value means the
    /// directory exists but its document is malformed, so commands must refuse rather than treat
    /// the profile as an empty one.</summary>
    public bool Readable { get; init; } = true;

    /// <summary>The current label, independent of the profile key.</summary>
    public string DisplayName { get; init; } = Name;
}

/// <summary>One profile operation's result.</summary>
public sealed record DrgProfileResult(
    DrgProfileSummary Profile,
    string? Previous,
    IReadOnlyList<string> Warnings);

/// <summary>The typed pak facts read without mounting it.</summary>
public sealed record DrgPakInfo(
    string Sha256,
    long Size,
    string PakVersion,
    string MountPoint,
    IReadOnlyList<string> Files,
    IReadOnlyList<string> InitSpacerig,
    IReadOnlyList<string> InitCave,
    bool HasAssetRegistry,
    IReadOnlyList<string>? Warnings = null)
{
    /// <summary>The number of entries in the pak.</summary>
    public int Entries => Files.Count;

    /// <summary>True when the pak contributes at least one game asset.</summary>
    public bool HasAssets => Files.Any(file =>
        file.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
        || file.EndsWith(".umap", StringComparison.OrdinalIgnoreCase));
}

/// <summary>One library-file integrity result.</summary>
public sealed record DrgVerifyEntry(string Name, bool Ok, string Detail);

/// <summary>The result of checking every profile entry against the content-addressed library.</summary>
public sealed record DrgVerifyReport(int Checked, int Failed, IReadOnlyList<DrgVerifyEntry> Entries);

/// <summary>The result of adding one or more mod sources.</summary>
public sealed record DrgModAddResult(
    IReadOnlyList<DrgProfileMod> Added,
    IReadOnlyList<string> Warnings)
{
    /// <summary>Selected entries whose source content was already current.</summary>
    public IReadOnlyList<string> Unchanged { get; init; } = [];
}

/// <summary>One mod line in a listing.</summary>
public sealed record DrgInstalledMod(
    string Name,
    bool Enabled,
    int Order,
    long Size,
    string Sha256,
    string Source,
    string? Url,
    string PakVersion,
    int Entries,
    int Issues = 0,
    int Conflicts = 0,
    bool HasAssetRegistry = false,
    long? ModIoModId = null,
    long? ModIoFileId = null,
    string? ModIoVersion = null,
    IReadOnlyList<long>? ModIoDependencies = null);

/// <summary>The result of a listing.</summary>
public sealed record DrgModsViewResult(
    IReadOnlyList<DrgInstalledMod> Mods,
    string Profile,
    DrgIntegrationState Integration)
{
    /// <summary>The profile audit when the caller requested one; null for a bare mutation view.</summary>
    public DrgAuditReport? Audit { get; init; }

    /// <summary>The mod.io update check when the caller asked for one.</summary>
    public DrgModIoUpdateReport? Updates { get; init; }
}

/// <summary>One mod.io entry's comparison with the catalogue's latest file.</summary>
public sealed record DrgModIoUpdateEntry(
    string Name,
    bool UpdateAvailable,
    long? InstalledFileId,
    long LatestFileId,
    string? InstalledVersion,
    string? LatestVersion,
    string Detail);

/// <summary>The result of checking every mod.io-backed entry without downloading content.</summary>
public sealed record DrgModIoUpdateReport(
    int Checked,
    int Updates,
    IReadOnlyList<DrgModIoUpdateEntry> Entries,
    IReadOnlyList<string> Warnings);

/// <summary>One mod download's progress, in bytes. Reported by the source fetcher and mapped by
/// the module onto the host's game-neutral progress sink.</summary>
public sealed record DrgTransferProgress(
    string Stage,
    string Item,
    long CompletedBytes,
    long TotalBytes);

/// <summary>One item of a pak rebuild. Reported by the integrator as it copies mod files and
/// patches game assets, so a long build is visible on the host's progress line.</summary>
public sealed record DrgBuildProgress(
    string Stage,
    string Item,
    long Completed,
    long Total);

/// <summary>One library pak examined by garbage collection.</summary>
public sealed record DrgGcFile(
    string Sha256,
    long Size,
    IReadOnlyList<string> Profiles);

/// <summary>The result of removing library paks that no profile references.</summary>
public sealed record DrgGcReport(
    int Files,
    int Referenced,
    int Orphaned,
    long OrphanedBytes,
    bool DryRun,
    IReadOnlyList<DrgGcFile> Removed,
    IReadOnlyList<string> Warnings);

/// <summary>The result of building and installing the active profile.</summary>
public sealed record DrgApplyResult(
    bool Installed,
    string Profile,
    int Mods,
    string PakPath,
    long Size,
    string Sha256,
    TimeSpan Duration,
    IReadOnlyList<string> Warnings);

/// <summary>The result of removing the integration pak.</summary>
public sealed record DrgUninstallResult(
    bool Removed,
    string? PakPath,
    string Detail,
    IReadOnlyList<string> Warnings);

/// <summary>The result of a Steam launch request.</summary>
public sealed record DrgLaunchResult(
    bool Accepted,
    bool Preview,
    string Action,
    string? Command,
    string? Error,
    string? Next,
    IReadOnlyList<string> Arguments,
    string? Warning,
    DrgIntegrationState Integration);

/// <summary>A full local snapshot: Steam, the install, the active profile and the integration pak.
/// No network request and no launch is involved.</summary>
public sealed record DrgStatus(
    bool SteamFound,
    string? SteamRoot,
    SteamClientState SteamClient,
    SteamSessionState SteamSession,
    SteamOwnershipState SteamOwnership,
    SteamDiscoveryReport? Discovery,
    DrgAppState App,
    DrgProfileSummary? ActiveProfile,
    int EnabledMods,
    bool Running,
    DrgIntegrationState Integration,
    bool RuntimeFilePresent,
    bool RuntimeFileCurrent,
    string Next,
    IReadOnlyList<string> Warnings,
    DrgAuditReport? Audit = null,
    SteamLaunchConfiguration? Launch = null)
{
    /// <summary>The provider snapshot this status was read from. It is carried to the launch path
    /// so one operation cannot mix a status read with a later provider.</summary>
    [JsonIgnore]
    public DrgIntegrationSnapshot? Provider { get; init; }
}

/// <summary>A request to add one source. <see cref="Name"/> is the profile-local display name.
/// <see cref="ReadPath"/> is an optional host-staged local file read instead of
/// <see cref="Value"/>; the profile records <see cref="Value"/>.</summary>
public sealed record DrgModSource(
    string Value,
    string? Name = null,
    string? ReadPath = null);
