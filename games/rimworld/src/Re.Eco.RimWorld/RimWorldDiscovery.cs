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
        && !name.Any(InvalidCharacters.Contains)
        && !name.Any(char.IsControl);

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

    /// <summary>Known direct-install and GOG directories, in preference order.</summary>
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
                    paths.Add(Path.Combine(programFiles, "RimWorld"));
                    paths.Add(Path.Combine(programFiles, "Steam", "steamapps", "common", "RimWorld"));
                }
                paths.Add(Path.Combine(userHome, "GOG Games", "RimWorld"));
                break;
            case RimWorldPlatform.MacOS:
                paths.Add(Path.Combine(userHome, "Applications", "RimWorld.app"));
                paths.Add("/Applications/RimWorld.app");
                paths.Add(Path.Combine(userHome, "GOG Games", "RimWorld"));
                break;
            default:
                paths.Add(Path.Combine(userHome, "GOG Games", "RimWorld"));
                paths.Add(Path.Combine(userHome, "Games", "RimWorld"));
                paths.Add(Path.Combine(userHome, "rimworld"));
                paths.Add(Path.Combine(userHome, "RimWorld"));
                paths.Add(Path.Combine(userHome, ".local", "share", "RimWorld"));
                break;
        }
        return paths;
    }

    /// <summary>True when a directory has the minimum shapes a RimWorld install exposes.</summary>
    public static bool LooksLikeGame(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return false;
        return Directory.Exists(Path.Combine(path, "Data"))
            || File.Exists(Path.Combine(path, "Version.txt"))
            || File.Exists(Path.Combine(path, "Data", "Version.txt"))
            || File.Exists(Path.Combine(path, "RimWorldLinux"))
            || File.Exists(Path.Combine(path, "RimWorldWin64.exe"))
            || Directory.Exists(Path.Combine(path, "RimWorld.app"));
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
                rejected.Add(path);
                continue;
            }
            var resolved = Path.GetFullPath(path);
            var version = ReadVersion(resolved);
            return new RimWorldInstall(
                resolved,
                config.Path,
                version?.Raw,
                version?.MajorMinor,
                source,
                config.Detail,
                source == "steam",
                source == "steam" ? resolved : null);
        }

        var detail = rejected.Count == 0
            ? "No RimWorld directory was configured or found in the known locations."
            : "No RimWorld install was found; checked: " + string.Join(", ", rejected);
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

    /// <summary>Reads the version from <c>Version.txt</c> or <c>Data/Version.txt</c>.</summary>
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
        return (DefaultConfigDir(platform, home, xdgConfigHome),
            "default configuration root");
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
