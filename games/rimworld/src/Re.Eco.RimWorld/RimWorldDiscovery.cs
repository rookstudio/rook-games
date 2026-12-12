using System.Text;
using System.Text.Json;

namespace Re.Eco.RimWorld;

/// <summary>The exact bytes of the launcher's JSON files. A command plans those bytes and the kernel
/// journal places them atomically; nothing here writes or deletes.</summary>
internal static class RimWorldAtomicFile
{
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    /// <summary>The bytes a JSON file holds, without a byte-order mark, so a planned write and the
    /// file a person edits by hand are the same text.</summary>
    internal static byte[] SerializeJson<T>(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, JsonOptions));
    }

    internal static T? ReadJson<T>(string path)
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOptions)
                : default;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException)
        {
            return default;
        }
    }
}

/// <summary>Validation for names the launcher uses as file or directory names. The rules are
/// deliberately local and boring: no separators, no traversal, no reserved device names.</summary>
public static class RimWorldNames
{
    private static readonly char[] InvalidCharacters =
    [
        '/', '\\', '\0', ':', '*', '?', '"', '<', '>', '|',
    ];

    private static readonly HashSet<string> WindowsReservedNames =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        };

    /// <summary>Whether a package id is usable: non-empty, no whitespace, and namespaced with a dot
    /// as RimWorld requires.</summary>
    public static bool IsValidPackageId(string? packageId) =>
        !string.IsNullOrWhiteSpace(packageId)
        && packageId.Contains('.', StringComparison.Ordinal)
        && !packageId.Any(char.IsWhiteSpace);

    /// <summary>Whether a profile or mod name can be used as one path segment.</summary>
    public static bool IsSafeFileStem(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && name.Length <= 120
        && name is not "." and not ".."
        && name.Trim().Length == name.Length
        && !name.EndsWith(".", StringComparison.Ordinal)
        && !name.EndsWith(' ')
        && !name.Any(InvalidCharacters.Contains)
        && !name.Any(char.IsControl)
        && !WindowsReservedNames.Contains(name.Split('.')[0]);

    /// <summary>Throws with an actionable message when a profile name is not a safe path segment.</summary>
    public static string RequireProfileName(string? name)
    {
        if (!IsSafeFileStem(name))
        {
            throw new InvalidOperationException(
                $"'{name}' is not a safe profile name. Use letters, digits, spaces, dots and dashes "
                + "without a path separator.");
        }
        return name!;
    }

    /// <summary>Builds a safe directory name from a mod's display name or an explicit override.</summary>
    public static string RequireModDirectoryName(string? name)
    {
        if (!IsSafeFileStem(name))
        {
            throw new InvalidOperationException(
                $"'{name}' cannot be used as a mod directory name. Pass --name with one plain "
                + "directory name without separators.");
        }
        return name!;
    }
}

/// <summary>Loads and saves the launcher-owned overrides under
/// <c>&lt;ProductPaths.Data&gt;/rimworld/settings.json</c>. Deployment settings are not written
/// here; they remain read-only fallbacks.</summary>
public sealed class RimWorldSettingsStore(string dataRoot)
{
    private IRimWorldJournal? _journal;

    /// <summary>The launcher-owned RimWorld state root.</summary>
    public string Root { get; } = Path.Combine(Path.GetFullPath(dataRoot), "rimworld");

    /// <summary>The JSON file holding explicit game and configuration overrides.</summary>
    public string SettingsFile => Path.Combine(Root, "settings.json");

    /// <summary>Timestamped backups of <c>ModsConfig.xml</c>.</summary>
    public string Backups => Path.Combine(Root, "backups");

    /// <summary>Saved load-order profiles.</summary>
    public string Profiles => Path.Combine(Root, "profiles");

    /// <summary>Binds the platform journal every write and removal goes through. Reading stays
    /// available without one, so a status page never needs the kernel.</summary>
    public void Bind(IRimWorldJournal journal)
    {
        ArgumentNullException.ThrowIfNull(journal);
        _journal = journal;
    }

    /// <summary>Reads stored overrides; a missing or malformed file means no overrides.</summary>
    public RimWorldSettings Load() =>
        RimWorldAtomicFile.ReadJson<RimWorldSettings>(SettingsFile) ?? new RimWorldSettings(null, null);

    /// <summary>Plans the override file's exact bytes under the launcher's data root and applies
    /// them through the journal.</summary>
    public void Save(RimWorldSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Journal.Apply(
            [RimWorldSteps.Write(Root, "settings.json", RimWorldAtomicFile.SerializeJson(settings))]);
    }

    /// <summary>Removes the override file, falling back to deployment settings and known paths. A
    /// delete of an absent file is a successful no-op, so clearing twice is the same as once.</summary>
    public void Clear() => Journal.Apply([RimWorldSteps.Delete(Root, "settings.json")]);

    private IRimWorldJournal Journal => _journal
        ?? throw new InvalidOperationException(
            "The RimWorld settings store is not bound to a journal; it cannot change settings.");
}

/// <summary>A parsed RimWorld version string such as <c>1.6.4633 rev1270</c>. Only the major and
/// minor pair is used for mod compatibility; the raw text is shown to a person.</summary>
public sealed record RimWorldVersion(string Raw, string MajorMinor)
{
    /// <summary>Parses the first whitespace-delimited token when it has a numeric major and minor
    /// component; returns null for an unreadable file.</summary>
    public static RimWorldVersion? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var first = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault();
        if (first is null)
            return null;
        var parts = first.Split('.');
        if (parts.Length < 2
            || !int.TryParse(parts[0], out _)
            || !int.TryParse(parts[1], out _))
            return null;
        return new RimWorldVersion(text.Trim(), $"{parts[0]}.{parts[1]}");
    }
}

/// <summary>Resolves the game directory and configuration root without requiring Steam. An explicit
/// override persisted by <c>rl rimworld setup</c> wins, then deployment settings, then the known
/// GOG/direct-install paths, and only last a Steam library that already holds app 294100.</summary>
public static class RimWorldDiscovery
{
    /// <summary>RimWorld's Steam application id.</summary>
    public const uint SteamAppId = 294100;

    /// <summary>The Linux, Windows and macOS configuration roots RimWorld writes.</summary>
    public static string DefaultConfigDir(
        RimWorldPlatform platform,
        string? home = null,
        string? xdgConfigHome = null)
    {
        var userHome = string.IsNullOrWhiteSpace(home)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : home;
        if (string.IsNullOrWhiteSpace(userHome))
            throw new InvalidOperationException("The current user's home directory is unavailable.");
        return platform switch
        {
            RimWorldPlatform.Windows => Path.Combine(
                userHome,
                "AppData",
                "LocalLow",
                "Ludeon Studios",
                "RimWorld by Ludeon Studios"),
            RimWorldPlatform.MacOS => Path.Combine(
                userHome,
                "Library",
                "Application Support",
                "RimWorld"),
            _ => Path.Combine(
                string.IsNullOrWhiteSpace(xdgConfigHome)
                    ? Path.Combine(userHome, ".config")
                    : xdgConfigHome,
                "unity3d",
                "Ludeon Studios",
                "RimWorld by Ludeon Studios"),
        };
    }

    /// <summary>The configuration roots RimWorld may write, in discovery preference order. On Windows
    /// the 1.7 location comes first and the older Studio name remains as the fallback; other
    /// platforms have a single root.</summary>
    public static IReadOnlyList<string> DefaultConfigDirs(
        RimWorldPlatform platform,
        string? home = null,
        string? xdgConfigHome = null)
    {
        if (platform != RimWorldPlatform.Windows)
            return [DefaultConfigDir(platform, home, xdgConfigHome)];
        var userHome = string.IsNullOrWhiteSpace(home)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : home;
        if (string.IsNullOrWhiteSpace(userHome))
            throw new InvalidOperationException("The current user's home directory is unavailable.");
        return
        [
            Path.Combine(userHome, "AppData", "LocalLow", "Ludeon Studios", "RimWorld"),
            Path.Combine(
                userHome,
                "AppData",
                "LocalLow",
                "Ludeon Studios",
                "RimWorld by Ludeon Studios"),
        ];
    }

    /// <summary>Known direct-install and GOG directories, in preference order. Parent directories
    /// precede their nested <c>game</c> directory so the enclosing install path is chosen when both
    /// describe the same files.</summary>
    public static IReadOnlyList<string> KnownGameDirs(RimWorldPlatform platform, string? home = null)
    {
        var userHome = string.IsNullOrWhiteSpace(home)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : home;
        var paths = new List<string>();
        if (string.IsNullOrWhiteSpace(userHome))
            return paths;
        switch (platform)
        {
            case RimWorldPlatform.Windows:
                foreach (var programFiles in new[]
                {
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                })
                {
                    if (string.IsNullOrWhiteSpace(programFiles))
                        continue;
                    paths.Add(Path.Combine(programFiles, "GOG Galaxy", "Games", "RimWorld"));
                    paths.Add(Path.Combine(programFiles, "GOG Games", "RimWorld"));
                    paths.Add(Path.Combine(programFiles, "RimWorld"));
                    paths.Add(Path.Combine(programFiles, "Steam", "steamapps", "common", "RimWorld"));
                }
                paths.Add(Path.Combine(userHome, "GOG Games", "RimWorld"));
                paths.Add(Path.Combine(userHome, "GOG", "Games", "RimWorld"));
                paths.Add(Path.Combine(userHome, "GOG", "Games", "RimWorld", "game"));
                break;
            case RimWorldPlatform.MacOS:
                paths.Add(Path.Combine(userHome, "Applications", "RimWorld.app"));
                paths.Add("/Applications/RimWorld.app");
                paths.Add(Path.Combine(userHome, "GOG Games", "RimWorld"));
                paths.Add(Path.Combine(userHome, "GOG", "Games", "RimWorld"));
                paths.Add(Path.Combine(userHome, "GOG", "Games", "RimWorld", "game"));
                break;
            default:
                paths.Add(Path.Combine(userHome, "GOG Games", "RimWorld"));
                paths.Add(Path.Combine(userHome, "Games", "RimWorld"));
                paths.Add(Path.Combine(userHome, "rimworld"));
                paths.Add(Path.Combine(userHome, "RimWorld"));
                paths.Add(Path.Combine(userHome, ".local", "share", "RimWorld"));
                paths.Add(Path.Combine(userHome, "GOG", "Games", "RimWorld"));
                paths.Add(Path.Combine(userHome, "GOG", "Games", "RimWorld", "game"));
                paths.Add(Path.Combine(userHome, "GOG Games", "RimWorld", "game"));
                break;
        }
        return paths;
    }

    /// <summary>Finds the directory that holds <c>Data</c> and mod content for a selected install
    /// path. Handles a direct install, GOG's nested <c>game</c> directory, and macOS bundles where
    /// content lives in <c>Contents/Resources</c> or beside the bundle. Returns null when no content
    /// directory exists.</summary>
    public static string? ResolveContentDir(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or PathTooLongException
            or NotSupportedException)
        {
            return null;
        }
        if (IsContentDir(full))
            return full;
        var nested = Path.Combine(full, "game");
        if (IsContentDir(nested))
            return nested;
        // A macOS GOG/direct layout can keep RimWorld.app below the selected folder rather than
        // above it; both the bundle root and its Contents/Resources can hold Data.
        foreach (var name in new[] { "RimWorld.app", "RimWorldMac.app" })
        {
            var child = Path.Combine(full, name);
            if (!Directory.Exists(child))
                continue;
            if (IsContentDir(child))
                return child;
            var resources = Path.Combine(child, "Contents", "Resources");
            if (IsContentDir(resources))
                return resources;
        }
        if (IsBundlePath(full))
        {
            var resources = Path.Combine(full, "Contents", "Resources");
            if (IsContentDir(resources))
                return resources;
        }
        var bundle = FindBundleDir(full);
        if (bundle is not null)
        {
            var resources = Path.Combine(bundle, "Contents", "Resources");
            if (IsContentDir(resources))
                return resources;
            var besideBundle = Path.GetDirectoryName(bundle);
            if (!string.IsNullOrEmpty(besideBundle) && IsContentDir(besideBundle))
                return besideBundle;
        }
        return null;
    }

    /// <summary>The nearest <c>.app</c> directory at or above the selected path, or null when the
    /// path is not inside or under a macOS bundle.</summary>
    public static string? FindBundleDir(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        string current;
        try
        {
            current = Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or PathTooLongException
            or NotSupportedException)
        {
            return null;
        }
        if (File.Exists(current))
        {
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent))
                return null;
            current = parent;
        }
        while (!string.IsNullOrEmpty(current))
        {
            if (IsBundlePath(current) && Directory.Exists(current))
                return current;
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent))
                break;
            current = parent;
        }
        return null;
    }

    private static bool IsContentDir(string path) =>
        Directory.Exists(path)
        && Directory.Exists(Path.Combine(path, "Data"))
        && (File.Exists(Path.Combine(path, "Version.txt"))
            || File.Exists(Path.Combine(path, "Data", "Version.txt"))
            || Directory.Exists(Path.Combine(path, "Data", "Core")));

    private static bool IsBundlePath(string path) =>
        Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            .EndsWith(".app", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when a directory has the minimum shapes a RimWorld install exposes: a content
    /// directory or a runnable native entrypoint.</summary>
    public static bool LooksLikeGame(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return false;
        if (ResolveContentDir(path) is not null)
            return true;
        foreach (var name in new[]
        {
            "RimWorld",
            "RimWorld.exe",
            "RimWorldLinux",
            "RimWorldWin64.exe",
            "RimWorldWin.exe",
        })
        {
            if (File.Exists(Path.Combine(path, name)))
                return true;
        }
        var bundle = FindBundleDir(path);
        return bundle is not null && ResolveContentDir(bundle) is not null;
    }

    /// <summary>Resolves the game and configuration roots from every local source.</summary>
    public static RimWorldInstall Resolve(RimWorldDiscoveryOptions? options = null)
    {
        options ??= new RimWorldDiscoveryOptions();
        var platform = options.Platform ?? CurrentPlatform();
        var home = options.Home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var xdg = options.XdgConfigHome;
        if (string.IsNullOrWhiteSpace(xdg))
        {
            var environment = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (!string.IsNullOrWhiteSpace(environment) && Path.IsPathFullyQualified(environment))
                xdg = environment;
        }
        var config = ResolveConfig(options, platform, home, xdg);
        var candidates = new List<(string Path, string Source)>();
        if (!string.IsNullOrWhiteSpace(options.Settings?.GameDir))
            candidates.Add((options.Settings.GameDir, "settings"));
        if (!string.IsNullOrWhiteSpace(options.EnvironmentGameDir))
            candidates.Add((options.EnvironmentGameDir, "environment"));
        foreach (var known in KnownGameDirs(platform, home))
            candidates.Add((known, "known-path"));
        var steamApp = options.Steam?.FindApp(SteamAppId);
        var steamInstall = steamApp?.InstallDirectory;
        if (!string.IsNullOrWhiteSpace(steamInstall))
            candidates.Add((steamInstall, "steam"));

        var rejected = new List<string>();
        foreach (var (path, source) in candidates)
        {
            var usable = LooksLikeGame(path)
                || (source == "steam"
                    && steamApp?.FullyInstalled == true
                    && Directory.Exists(path));
            if (!usable)
            {
                rejected.Add(DescribeCandidate(path));
                continue;
            }
            var resolved = Path.GetFullPath(path);
            var content = ResolveContentDir(resolved);
            var contentDir = content is null ? null : Path.GetFullPath(content);
            if (contentDir is not null
                && string.Equals(contentDir, resolved, StringComparison.Ordinal))
            {
                contentDir = null;
            }
            var version = ReadVersion(contentDir ?? resolved);
            return new RimWorldInstall(
                resolved,
                config.Path,
                version?.Raw,
                version?.MajorMinor,
                source,
                config.Detail,
                source == "steam",
                source == "steam" ? resolved : null)
            {
                ContentDir = contentDir,
                BundleDir = FindBundleDir(resolved),
            };
        }

        var detail = rejected.Count == 0
            ? "No RimWorld directory was configured or found in the known locations."
            : "No RimWorld install was found; checked: " + string.Join(", ", rejected)
                + "; " + config.Detail;
        return new RimWorldInstall(
            null,
            config.Path,
            null,
            null,
            "none",
            detail,
            false,
            null);
    }

    private static string DescribeCandidate(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            return Directory.Exists(full) ? full : $"{full} (missing)";
        }
        catch (Exception exception) when (exception is ArgumentException or PathTooLongException
            or NotSupportedException)
        {
            return path;
        }
    }

    /// <summary>Reads the version from a content directory's <c>Version.txt</c> or
    /// <c>Data/Version.txt</c>.</summary>
    public static RimWorldVersion? ReadVersion(string gameDir)
    {
        foreach (var relative in new[] { "Version.txt", Path.Combine("Data", "Version.txt") })
        {
            var path = Path.Combine(gameDir, relative);
            try
            {
                if (File.Exists(path))
                    return RimWorldVersion.Parse(File.ReadAllText(path));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Try the next location; a missing version is not fatal.
            }
        }
        return null;
    }

    /// <summary>The platform this process runs on, used when a caller does not pin one.</summary>
    public static RimWorldPlatform CurrentPlatform()
    {
        if (OperatingSystem.IsWindows())
            return RimWorldPlatform.Windows;
        if (OperatingSystem.IsMacOS())
            return RimWorldPlatform.MacOS;
        return RimWorldPlatform.Linux;
    }

    private static (string Path, string Detail) ResolveConfig(
        RimWorldDiscoveryOptions options,
        RimWorldPlatform platform,
        string? home,
        string? xdgConfigHome)
    {
        if (!string.IsNullOrWhiteSpace(options.Settings?.ConfigDir))
            return (Path.GetFullPath(options.Settings.ConfigDir), "configuration override from settings");
        if (!string.IsNullOrWhiteSpace(options.EnvironmentConfigDir))
        {
            return (Path.GetFullPath(options.EnvironmentConfigDir),
                "configuration from RL_RIMWORLD_CONFIG");
        }
        var candidates = DefaultConfigDirs(platform, home, xdgConfigHome);
        foreach (var candidate in candidates)
        {
            if (File.Exists(Path.Combine(candidate, "Config", "ModsConfig.xml")))
            {
                return (Path.GetFullPath(candidate),
                    $"configuration root {candidate} (ModsConfig.xml present)");
            }
        }
        foreach (var candidate in candidates)
        {
            if (Directory.Exists(Path.Combine(candidate, "Config")))
            {
                return (Path.GetFullPath(candidate),
                    $"configuration root {candidate} (Config directory present)");
            }
        }
        var fallback = platform == RimWorldPlatform.Windows
            ? candidates[^1]
            : candidates[0];
        return (Path.GetFullPath(fallback),
            $"default configuration root {fallback}");
    }
}

/// <summary>Explicit inputs to discovery so tests can describe a machine without touching it.</summary>
public sealed record RimWorldDiscoveryOptions(
    RimWorldSettings? Settings = null,
    string? EnvironmentGameDir = null,
    string? EnvironmentConfigDir = null,
    Re.Steam.SteamEnvironment? Steam = null,
    string? Home = null,
    string? XdgConfigHome = null,
    RimWorldPlatform? Platform = null);
