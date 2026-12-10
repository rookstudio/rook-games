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

/// <summary>One parsed <c>About.xml</c>. Missing optional fields stay empty rather than null so
/// sorting and validation read one shape.</summary>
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
    IReadOnlyList<string> IncompatibleWith);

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

    /// <summary>The first active-version token the game reports, for a compact display.</summary>
    public string? SupportedVersionText =>
        SupportedVersions.Count == 0 ? null : string.Join(", ", SupportedVersions);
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
    /// <summary>Whether a usable game directory was found.</summary>
    public bool Found => GameDir is not null;

    /// <summary>The game's mod directory, when the game was found.</summary>
    public string? ModsDir => GameDir is null ? null : Path.Combine(GameDir, "Mods");

    /// <summary>The game's official content directory, when the game was found.</summary>
    public string? DataDir => GameDir is null ? null : Path.Combine(GameDir, "Data");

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

    /// <summary>Whether a cycle, a missing dependency or an uninstalled active id makes an ordinary
    /// write unsafe.</summary>
    public bool HasBlockingIssues =>
        CycleMembers.Count > 0 || MissingDependencies.Count > 0 || MissingActiveMods.Count > 0;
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
}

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
    string? Error);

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
