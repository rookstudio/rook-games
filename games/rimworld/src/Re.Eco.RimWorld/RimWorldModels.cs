using Re.Steam;

namespace Re.Eco.RimWorld;

/// <summary>Where an installed mod came from. Official content ships inside the game directory,
/// local mods live under <c>Mods</c>, and Workshop mods come from a Steam library when one already
/// holds app 294100 content.</summary>
public enum RimWorldModSource
{
    /// <summary>Official Core or DLC content under <c>Data</c>.</summary>
    Official,

    /// <summary>A mod directory under the game's <c>Mods</c> folder.</summary>
    Local,

    /// <summary>A downloaded Steam Workshop item under app 294100.</summary>
    Workshop,
}

/// <summary>The host platform a path mapping is built for. Tests pass an explicit value so path
/// rules are checked without depending on the machine running them.</summary>
public enum RimWorldPlatform
{
    /// <summary>Linux and other XDG desktops.</summary>
    Linux,

    /// <summary>Windows.</summary>
    Windows,

    /// <summary>macOS.</summary>
    MacOS,
}

/// <summary>One declared dependency. RimWorld 1.6 lets a dependency name alternative package ids
/// and a Steam Workshop link, so a sorter can accept either installed variant and tell a person
/// where to download the missing one.</summary>
public sealed record RimWorldDependency(
    string PackageId,
    string? DisplayName = null,
    ulong? WorkshopId = null,
    IReadOnlyList<string>? AlternativePackageIds = null)
{
    /// <summary>Every id that satisfies this dependency, primary first.</summary>
    public IEnumerable<string> AllPackageIds =>
        AlternativePackageIds is { Count: > 0 }
            ? new[] { PackageId }.Concat(AlternativePackageIds)
            : [PackageId];

    /// <summary>Whether an active package id satisfies this dependency.</summary>
    public bool IsSatisfiedBy(string packageId) =>
        string.Equals(PackageId, packageId, StringComparison.OrdinalIgnoreCase)
        || (AlternativePackageIds?.Contains(packageId, StringComparer.OrdinalIgnoreCase) ?? false);

    /// <summary>The simple form used by files that only declare a package id.</summary>
    public static RimWorldDependency FromPackageId(string packageId) => new(packageId);
}

/// <summary>One parsed <c>About.xml</c>. Missing optional fields stay empty rather than null so
/// sorting and validation read one shape. <see cref="DependencyDetails"/> carries the 1.6
/// alternatives and Workshop links; <see cref="Dependencies"/> remains the flat id list.</summary>
public sealed record RimWorldAbout(
    string Name,
    string? Author,
    string PackageId,
    string? ModVersion,
    IReadOnlyList<string> SupportedVersions,
    IReadOnlyList<string> Dependencies,
    IReadOnlyList<string> LoadAfter,
    IReadOnlyList<string> LoadBefore,
    IReadOnlyList<string> ForceLoadAfter,
    IReadOnlyList<string> ForceLoadBefore,
    IReadOnlyList<string> IncompatibleWith)
{
    /// <summary>Dependency records with names, alternatives and Workshop ids, when the file declared
    /// them. Empty means <see cref="Dependencies"/> is the complete answer.</summary>
    public IReadOnlyList<RimWorldDependency> DependencyDetails { get; init; } = [];

    /// <summary>Every author from <c>authors</c>, or the split <c>author</c> text.</summary>
    public IReadOnlyList<string> Authors { get; init; } = [];

    /// <summary>The mod's own link, usually its Workshop or forum page.</summary>
    public string? Url { get; init; }

    /// <summary>The short description a manager can show without reading the whole document.</summary>
    public string? Description { get; init; }
}

/// <summary>An installed mod plus the identity fields RimWorld reads from <c>About.xml</c>.</summary>
public sealed record RimWorldMod(
    string Name,
    string? Author,
    string PackageId,
    string? ModVersion,
    IReadOnlyList<string> SupportedVersions,
    IReadOnlyList<string> Dependencies,
    IReadOnlyList<string> LoadAfter,
    IReadOnlyList<string> LoadBefore,
    IReadOnlyList<string> ForceLoadAfter,
    IReadOnlyList<string> ForceLoadBefore,
    IReadOnlyList<string> IncompatibleWith,
    RimWorldModSource Source,
    string Path,
    ulong? PublishedFileId = null)
{
    /// <summary>Whether the id appears in <c>ModsConfig.xml</c>, compared case-insensitively.</summary>
    public bool Active { get; init; }

    /// <summary>Dependency records with names, alternatives and Workshop ids, when the file declared
    /// them. Empty means <see cref="RimWorldMod.Dependencies"/> is the complete answer.</summary>
    public IReadOnlyList<RimWorldDependency> DependencyDetails { get; init; } = [];

    /// <summary>Every author from <c>authors</c>, or the split <c>author</c> text.</summary>
    public IReadOnlyList<string> Authors { get; init; } = [];

    /// <summary>The mod's own page, usually its Workshop or forum link.</summary>
    public string? Url { get; init; }

    /// <summary>The short description from <c>About.xml</c>.</summary>
    public string? Description { get; init; }

    /// <summary>The first active-version token the game reports, for a compact display.</summary>
    public string? SupportedVersionText =>
        SupportedVersions.Count == 0 ? null : string.Join(", ", SupportedVersions);

    /// <summary>Whether one active id satisfies a declared dependency, honouring 1.6
    /// <c>alternativePackageIds</c>.</summary>
    public bool Satisfies(RimWorldDependency dependency, string activePackageId) =>
        dependency.IsSatisfiedBy(activePackageId);

    /// <summary>The dependency record for a package id, or a simple id-only record when the file
    /// declared no richer metadata.</summary>
    public RimWorldDependency Dependency(string packageId)
    {
        foreach (var dependency in DependencyDetails)
        {
            if (string.Equals(dependency.PackageId, packageId, StringComparison.OrdinalIgnoreCase))
                return dependency;
        }
        return RimWorldDependency.FromPackageId(packageId);
    }
}

/// <summary>Two installed mods that claim the same package id. Both paths are kept so a person can
/// remove the copy they did not intend to load.</summary>
public sealed record RimWorldDuplicate(string PackageId, IReadOnlyList<string> Paths);

/// <summary>A typed finding produced by scanning, sorting or validating. The code is stable for
/// machine surfaces; the message is the actionable text a person reads.</summary>
public sealed record RimWorldDiagnostic(
    string Code,
    string Severity,
    string Message,
    string? PackageId = null,
    IReadOnlyList<string>? Paths = null)
{
    /// <summary>A finding that blocks a safe write.</summary>
    public static RimWorldDiagnostic Error(
        string code, string message, string? packageId = null, IReadOnlyList<string>? paths = null) =>
        new(code, "error", message, packageId, paths);

    /// <summary>A finding worth showing but not a reason to refuse a write.</summary>
    public static RimWorldDiagnostic Warning(
        string code, string message, string? packageId = null, IReadOnlyList<string>? paths = null) =>
        new(code, "warning", message, packageId, paths);

    /// <summary>Context that explains what the launcher found.</summary>
    public static RimWorldDiagnostic Info(string code, string message) =>
        new(code, "info", message);
}

/// <summary>Stable diagnostic codes shared with module surfaces and tests.</summary>
public static class RimWorldDiagnosticCodes
{
    /// <summary>A mod directory has no <c>About/About.xml</c>.</summary>
    public const string MissingAbout = "missing-about";

    /// <summary>The package id is empty or has no namespace dot.</summary>
    public const string InvalidPackageId = "invalid-package-id";

    /// <summary><c>About.xml</c> exists but cannot be parsed.</summary>
    public const string UnreadableAbout = "unreadable-about";

    /// <summary>More than one installed mod claims the same package id.</summary>
    public const string DuplicatePackageId = "duplicate-package-id";

    /// <summary>An active mod depends on a package that is not active.</summary>
    public const string MissingDependency = "missing-dependency";

    /// <summary>An active package id is not installed.</summary>
    public const string MissingActiveMod = "missing-active-mod";

    /// <summary>The active set contains a dependency cycle.</summary>
    public const string Cycle = "cycle";

    /// <summary>Two active mods declare each other incompatible.</summary>
    public const string Incompatible = "incompatible";

    /// <summary>The game version is outside a mod's <c>supportedVersions</c>.</summary>
    public const string UnsupportedVersion = "unsupported-version";

    /// <summary><c>ModsConfig.xml</c> exists but cannot be read.</summary>
    public const string UnreadableModsConfig = "unreadable-mods-config";

    /// <summary><c>LoadFolders.xml</c> lists no folder for the running game version.</summary>
    public const string NoLoadFolder = "no-load-folder";

    /// <summary>A folder named by <c>LoadFolders.xml</c> does not exist on disk.</summary>
    public const string LoadFolderMissing = "load-folder-missing";

    /// <summary>A community or user rule cannot be honored because another rule or dependency
    /// forces the opposite order.</summary>
    public const string RuleConflict = "rule-conflict";

    /// <summary>A rule marks a framework mod that no active mod depends on.</summary>
    public const string UnusedFramework = "unused-framework";

    /// <summary>A rules file exists but cannot be parsed.</summary>
    public const string UnreadableRules = "unreadable-rules";

    /// <summary>Enabling a mod enabled one of its installed dependencies.</summary>
    public const string AutoEnabled = "auto-enabled";

    /// <summary>Disabling a mod leaves another active mod without a dependency.</summary>
    public const string BrokenDependency = "broken-dependency";

    /// <summary>Steam records a DLC app but its content folder is missing.</summary>
    public const string DlcContentMissing = "dlc-content-missing";

    /// <summary>A DLC folder is present while Steam records other DLC but not this app.</summary>
    public const string DlcManifestMismatch = "dlc-manifest-mismatch";

    /// <summary>Steam records a DLC app with no known RimWorld folder mapping.</summary>
    public const string DlcUnknownApp = "dlc-unknown-app";

    /// <summary>A loadAfter/loadBefore target that is not part of the active set.</summary>
    public const string MissingReference = "missing-reference";

    /// <summary>A profile targets a different major/minor game version than the install.</summary>
    public const string ProfileVersionMismatch = "profile-version-mismatch";

    /// <summary>A profile enables a local mod that is not installed.</summary>
    public const string ProfileMissingMod = "profile-missing-mod";

    /// <summary>A profile enables official content or a DLC that is not installed.</summary>
    public const string ProfileMissingDlc = "profile-missing-dlc";

    /// <summary>A profile enables a mod whose required dependency is not installed.</summary>
    public const string ProfileMissingDependency = "profile-missing-dependency";

    /// <summary>A profile enables a mod but not an installed dependency it requires.</summary>
    public const string ProfileDependencyNotEnabled = "profile-dependency-not-enabled";
}

/// <summary>The result of scanning every install surface: official content, local mods and
/// Workshop content already downloaded by Steam.</summary>
public sealed record RimWorldCatalogResult(
    IReadOnlyList<RimWorldMod> Mods,
    IReadOnlyList<RimWorldDiagnostic> Issues,
    IReadOnlyList<RimWorldDuplicate> Duplicates);

/// <summary>The resolved game and configuration roots. A missing game directory is not an error:
/// the status page explains which candidate the launcher tried.</summary>
public sealed record RimWorldInstall(
    string? GameDir,
    string ConfigDir,
    string? Version,
    string? GameVersion,
    string Source,
    string? Detail,
    bool FromSteam,
    string? SteamInstallDir)
{
    /// <summary>The directory that actually holds <c>Data</c> and <c>Mods</c>. A macOS app bundle or
    /// a split GOG layout can put them below the selected game path; null means <see cref="GameDir"/>
    /// is already the content directory.</summary>
    public string? ContentDir { get; init; }

    /// <summary>The macOS <c>.app</c> bundle that owns the executable, when the layout has one.</summary>
    public string? BundleDir { get; init; }

    /// <summary>Whether a usable game directory was found.</summary>
    public bool Found => GameDir is not null;

    /// <summary>The directory every mod path is resolved against.</summary>
    public string? ContentRoot => ContentDir ?? GameDir;

    /// <summary>The game's mod directory, when the game was found.</summary>
    public string? ModsDir => ContentRoot is null ? null : Path.Combine(ContentRoot, "Mods");

    /// <summary>The game's official content directory, when the game was found.</summary>
    public string? DataDir => ContentRoot is null ? null : Path.Combine(ContentRoot, "Data");

    /// <summary><c>ModsConfig.xml</c> under the resolved configuration root.</summary>
    public string ModsConfigPath => Path.Combine(ConfigDir, "Config", "ModsConfig.xml");
}

/// <summary>The typed status payload of <c>rl rimworld status</c>.</summary>
public sealed record RimWorldStatus(
    bool Found,
    string? GameDir,
    string ConfigDir,
    string? Version,
    string? GameVersion,
    string InstallSource,
    string? Detail,
    string ModsConfigPath,
    bool ModsConfigPresent,
    bool GameRunning,
    bool SteamFound,
    int ModCount,
    int ActiveCount,
    int OfficialCount,
    int LocalCount,
    int WorkshopCount,
    IReadOnlyList<RimWorldMod> Mods,
    IReadOnlyList<RimWorldDiagnostic> Issues,
    string Next)
{
    /// <summary>Whether the active order already satisfies every load-after edge, dependency and
    /// pin. False means <c>rl rimworld mods sort</c> has a different, safer order.</summary>
    public bool LoadOrderClean { get; init; } = true;

    /// <summary>Sort findings behind <see cref="LoadOrderClean"/>; empty when the order is clean.</summary>
    public IReadOnlyList<RimWorldDiagnostic> SortDiagnostics { get; init; } = [];

    /// <summary>The package ids <c>ModsConfig.xml</c> currently names, in file order and with each
    /// installed id's canonical spelling. When the file is absent or unreadable, the official
    /// content fallback the game would create stands in for it.</summary>
    public IReadOnlyList<string> ActiveMods { get; init; } = [];

    /// <summary>Community and user sorting rules that match at least one active mod.</summary>
    public int RulesApplied { get; init; }

    /// <summary>Recorded Workshop items Steam has republished since the launcher recorded them.</summary>
    public int OutdatedWorkshopItems { get; init; }

    /// <summary>Official expansion content reconciled between Steam depots and the Data folders.</summary>
    public IReadOnlyList<RimWorldDlcContent> Dlc { get; init; } = [];
}

/// <summary>The recorded Workshop items compared with their on-disk bytes. This is a size check,
/// not a hash: a same-size change is invisible, and the command never repairs or deletes content.</summary>
public sealed record RimWorldWorkshopIntegrityView(
    IReadOnlyList<SteamWorkshopIntegrity> Items)
{
    /// <summary>Items whose measured bytes equal Steam's recorded size.</summary>
    public int Complete => Count(SteamWorkshopIntegrityState.Complete);

    /// <summary>Items that exist but contain fewer bytes than Steam recorded.</summary>
    public int Incomplete => Count(SteamWorkshopIntegrityState.Incomplete);

    /// <summary>Recorded items whose content directory is gone.</summary>
    public int Missing => Count(SteamWorkshopIntegrityState.Missing);

    /// <summary>Items with more bytes than Steam recorded, often a local write into the item.</summary>
    public int Extra => Count(SteamWorkshopIntegrityState.Extra);

    /// <summary>Items Steam recorded without a usable size, or directories that could not be read.</summary>
    public int Unknown => Count(SteamWorkshopIntegrityState.Unknown);

    private int Count(string state) => Items.Count(item => item.State == state);
}

/// <summary>The exact command form of <see cref="RimWorldStatus.Next"/>: the CLI route without the
/// <c>rl</c> prefix and its arguments. A next step that is an advisory rather than a command has no
/// typed form.</summary>
public sealed record RimWorldNextStep(string Route, IReadOnlyList<string> Arguments);

/// <summary>The typed payload of a mod listing or search.</summary>
public sealed record RimWorldModsView(IReadOnlyList<RimWorldMod> Mods)
{
    /// <summary>Every match before the optional limit was applied.</summary>
    public int Total { get; init; } = Mods.Count;

    /// <summary>Scan findings, including skipped and duplicate mods.</summary>
    public IReadOnlyList<RimWorldDiagnostic> Issues { get; init; } = [];

    /// <summary>Whether inactive mods were included.</summary>
    public bool IncludeInactive { get; init; }

    /// <summary>The search text, when the command was a search.</summary>
    public string? Query { get; init; }

    /// <summary>Non-fatal findings from the last mutation, such as an auto-enabled dependency.</summary>
    public IReadOnlyList<RimWorldDiagnostic> Warnings { get; init; } = [];

    /// <summary>Dependencies enabled because an explicitly enabled mod requires them.</summary>
    public IReadOnlyList<string> AutoEnabled { get; init; } = [];
}

/// <summary>The result of computing a load order. <see cref="Order"/> is complete only when no
/// cycle was found; a forced write appends cycle members alphabetically.</summary>
public sealed record RimWorldSortResult(
    IReadOnlyList<string> Order,
    IReadOnlyList<RimWorldDiagnostic> Diagnostics,
    IReadOnlyList<string> CycleMembers,
    IReadOnlyList<string> MissingDependencies,
    IReadOnlyList<string> IncompatiblePairs,
    IReadOnlyList<string> UnsupportedVersions)
{
    /// <summary>Active package ids that are not installed. A sort must not silently drop them.</summary>
    public IReadOnlyList<string> MissingActiveMods { get; init; } = [];

    /// <summary>Forced loadAfter/loadBefore targets that no active mod satisfies.</summary>
    public IReadOnlyList<string> MissingReferences { get; init; } = [];

    /// <summary>Whether a cycle, a missing dependency, an uninstalled active id or a dangling
    /// forced edge makes an ordinary write unsafe.</summary>
    public bool HasBlockingIssues =>
        CycleMembers.Count > 0 || MissingDependencies.Count > 0 || MissingActiveMods.Count > 0
        || MissingReferences.Count > 0;

    /// <summary>Community and user rules that matched an active mod.</summary>
    public int RulesApplied { get; init; }
}

/// <summary>The typed payload of <c>rl rimworld mods.sort</c>.</summary>
public sealed record RimWorldSortView(
    bool Applied,
    bool Preview,
    IReadOnlyList<string> Order,
    IReadOnlyList<RimWorldDiagnostic> Diagnostics,
    IReadOnlyList<string> CycleMembers,
    IReadOnlyList<string> MissingDependencies,
    IReadOnlyList<string> IncompatiblePairs,
    IReadOnlyList<string> UnsupportedVersions,
    string ModsConfigPath)
{
    /// <summary>Active ids that are not installed and would be dropped by an ordinary apply.</summary>
    public IReadOnlyList<string> MissingActiveMods { get; init; } = [];

    /// <summary>Community and user rules that matched an active mod.</summary>
    public int RulesApplied { get; init; }
}

/// <summary>The typed payload of <c>rl rimworld mods.validate</c>.</summary>
public sealed record RimWorldValidationView(
    bool Valid,
    IReadOnlyList<RimWorldDiagnostic> Diagnostics,
    int ModCount,
    int ActiveCount,
    int DuplicateCount,
    int MissingDependencyCount,
    int CycleCount,
    int IncompatibleCount,
    int UnsupportedVersionCount)
{
    /// <summary>The configuration file the validation read.</summary>
    public string? ModsConfigPath { get; init; }

    /// <summary>Community and user rules that matched an active mod.</summary>
    public int RulesApplied { get; init; }

    /// <summary>Active mods whose <c>LoadFolders.xml</c> has no folder for the running version.</summary>
    public int LoadFolderIssues { get; init; }
}

/// <summary>One package a mod declares, seen from the installed catalog.</summary>
public sealed record RimWorldDependencyEntry(
    string PackageId,
    string? DisplayName,
    ulong? WorkshopId,
    IReadOnlyList<string> AlternativePackageIds,
    IReadOnlyList<string> RequiredBy,
    bool Installed,
    bool Active,
    string? Path)
{
    /// <summary>Whether the dependency can be downloaded from a declared Workshop link.</summary>
    public bool Downloadable => WorkshopId is not null;

    /// <summary>The command that installs this dependency when a Workshop id is known.</summary>
    public string? InstallCommand =>
        WorkshopId is { } id ? $"rl rimworld mods install {id}" : null;
}

/// <summary>The typed payload of <c>rl rimworld mods deps</c>: missing, inactive and satisfied
/// dependencies for the installed set, each with the mods that require it.</summary>
public sealed record RimWorldDependencyView(
    IReadOnlyList<RimWorldDependencyEntry> Missing,
    IReadOnlyList<RimWorldDependencyEntry> Inactive,
    IReadOnlyList<RimWorldDependencyEntry> Satisfied,
    IReadOnlyList<RimWorldDiagnostic> Diagnostics)
{
    /// <summary>Dependencies with a declared Workshop link that a command can fetch.</summary>
    public IReadOnlyList<RimWorldDependencyEntry> Downloadable { get; init; } = [];

    /// <summary>The next useful command.</summary>
    public string Next { get; init; } = "rl rimworld mods sort";
}

/// <summary>One rule shown by <c>rl rimworld rules list</c>.</summary>
public sealed record RimWorldRuleSummary(
    string PackageId,
    string? Comment,
    int LoadAfter,
    int LoadBefore,
    int IncompatibleWith,
    bool LoadTop,
    bool LoadBottom,
    bool IsFramework,
    IReadOnlyList<string> ActiveTargets);

/// <summary>The typed payload of <c>rl rimworld rules list</c>.</summary>
public sealed record RimWorldRulesView(
    int Count,
    IReadOnlyList<string> Sources,
    IReadOnlyList<RimWorldRuleSummary> Rules,
    IReadOnlyList<string> Warnings)
{
    /// <summary>Rules whose source package is installed.</summary>
    public int InstalledCount { get; init; }

    /// <summary>Rules that match an active mod.</summary>
    public int ActiveCount { get; init; }
}

/// <summary>The typed payload of <c>rl rimworld rules import</c>.</summary>
public sealed record RimWorldRulesImportView(
    string Source,
    string Target,
    int Count,
    bool Replaced);

/// <summary>One saved profile as a listing shows it.</summary>
public sealed record RimWorldProfileSummary(
    string Name,
    string? GameVersion,
    DateTimeOffset SavedAt,
    int ModCount,
    string Path);

/// <summary>A saved load-order profile. <see cref="SchemaVersion"/> is independent of the launcher
/// assembly version; the file format only changes when the shape changes incompatibly.</summary>
public sealed record RimWorldProfile(
    int SchemaVersion,
    string Name,
    string? GameVersion,
    DateTimeOffset SavedAt,
    IReadOnlyList<string> ActiveMods)
{
    /// <summary>The current profile schema written by this build.</summary>
    public const int CurrentSchemaVersion = 1;
}

/// <summary>The typed payload of <c>rl rimworld profiles.list</c>.</summary>
public sealed record RimWorldProfilesView(
    IReadOnlyList<RimWorldProfileSummary> Profiles,
    string Directory);

/// <summary>The typed payload of every single-profile command.</summary>
public sealed record RimWorldProfileView(string Action, RimWorldProfile Profile, string Path)
{
    /// <summary>Active package ids that are not installed on this machine.</summary>
    public IReadOnlyList<string> MissingMods { get; init; } = [];

    /// <summary>Every preflight finding the apply reported. Blocking findings refuse the write;
    /// the warnings travel with a successful apply.</summary>
    public IReadOnlyList<RimWorldDiagnostic> Findings { get; init; } = [];
}

/// <summary>The settings the setup command persisted. Deployment settings are read-only fallbacks
/// and are not written here.</summary>
public sealed record RimWorldSettings(string? GameDir, string? ConfigDir)
{
    /// <summary>True when no explicit override is stored.</summary>
    public bool IsEmpty => string.IsNullOrWhiteSpace(GameDir) && string.IsNullOrWhiteSpace(ConfigDir);
}

/// <summary>The typed payload of <c>rl rimworld setup</c>.</summary>
public sealed record RimWorldSetupView(
    string? GameDir,
    string? ConfigDir,
    bool Cleared,
    string SettingsFile,
    string? Note);

/// <summary>The typed payload of <c>rl rimworld play</c>.</summary>
public sealed record RimWorldPlayView(
    string Action,
    bool Preview,
    bool Launched,
    string? Program,
    IReadOnlyList<string> Arguments,
    string? SteamFallback,
    string? Error)
{
    /// <summary>Non-fatal warnings from the launch gate or workflow.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>The exact command that continues a stopped play, when one is known.</summary>
    public string? Next { get; init; }
}

/// <summary>The result of importing one mod directory or archive.</summary>
public sealed record RimWorldImportResult(
    string Source,
    string TargetDir,
    string PackageId,
    string Name,
    bool Extracted);

/// <summary>The typed payload of <c>rl rimworld mods.import</c>.</summary>
public sealed record RimWorldImportView(
    string Source,
    string TargetDir,
    string PackageId,
    string Name,
    bool Extracted);

/// <summary>The low-level result of a launch decision, before the module turns it into a payload.</summary>
public sealed record RimWorldPlayResult(
    string Action,
    bool Preview,
    bool Launched,
    string? Program,
    IReadOnlyList<string> Arguments,
    string? SteamFallback,
    string? Error)
{
    /// <summary>The exact command a person can run to continue.</summary>
    public string Next { get; init; } = "rl rimworld play --allow-launch";
}

/// <summary>The outcome of a sort that can write. <see cref="Applied"/> is false for a preview.</summary>
public sealed record RimWorldSortOutcome(RimWorldSortResult Sort, bool Applied, string ModsConfigPath);
