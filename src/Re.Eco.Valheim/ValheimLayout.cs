namespace Re.Eco.Valheim;

/// <summary>The launcher-owned Valheim state and the game's own directories. The launcher data root
/// holds profiles and the loader manifest; the game directory holds the Steam install and BepInEx;
/// the game data root holds IronGate's worlds and configuration and is never rewritten here.</summary>
public sealed record ValheimLayout(
    string LauncherRoot,
    string? GameDirectory,
    string GameDataRoot)
{
    /// <summary>Where the installed loader manifest is recorded.</summary>
    public string LoaderFile => Path.Combine(LauncherRoot, "loader.json");

    /// <summary>The directory that owns every profile.</summary>
    public string ProfilesRoot => Path.Combine(LauncherRoot, "profiles");

    /// <summary>The file naming the active profile.</summary>
    public string ActiveProfileFile => Path.Combine(LauncherRoot, "active-profile");

    /// <summary>The BepInEx directory inside the game install, or null when the game is absent.</summary>
    public string? BepInExDirectory =>
        GameDirectory is null ? null : Path.Combine(GameDirectory, "BepInEx");

    /// <summary>The loader start script inside the game install, or null when the game is absent.</summary>
    public string? StartScriptPath =>
        GameDirectory is null ? null : Path.Combine(GameDirectory, ValheimSteam.StartScript);

    /// <summary>The directory one profile owns.</summary>
    public string ProfileRoot(string name) => Path.Combine(ProfilesRoot, name);

    /// <summary>The launcher-owned directory for a known profile name.</summary>
    public string ProfileFile(string name) =>
        Path.Combine(ProfileRoot(name), "profile.json");

    /// <summary>Builds a layout from explicit launcher data and an optional Steam install.</summary>
    public static ValheimLayout Create(
        string launcherRoot,
        string? gameDirectory,
        string? home = null,
        string? xdgConfigHome = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(launcherRoot);
        var data = Path.GetFullPath(launcherRoot);
        var game = string.IsNullOrWhiteSpace(gameDirectory)
            ? null
            : Path.GetFullPath(gameDirectory);
        return new ValheimLayout(data, game, GameDataRootFor(home, xdgConfigHome));
    }

    /// <summary>Resolves IronGate's per-user data directory for the current platform.</summary>
    public static string GameDataRootFor(string? home = null, string? xdgConfigHome = null)
    {
        if (OperatingSystem.IsWindows())
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var parent = string.IsNullOrWhiteSpace(local) ? null : Path.GetDirectoryName(local);
            var user = home ?? UserHome();
            var baseDirectory = string.IsNullOrWhiteSpace(parent)
                ? Path.Combine(user, "AppData")
                : parent;
            return Path.GetFullPath(Path.Combine(baseDirectory, "LocalLow", "IronGate", "Valheim"));
        }

        if (OperatingSystem.IsMacOS())
        {
            var user = home ?? UserHome();
            return Path.GetFullPath(Path.Combine(
                user, "Library", "Application Support", "unity.IronGate.Valheim"));
        }

        var config = xdgConfigHome;
        if (string.IsNullOrWhiteSpace(config))
            config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrWhiteSpace(config))
            config = Path.Combine(home ?? UserHome(), ".config");
        return Path.GetFullPath(Path.Combine(config, "unity3d", "IronGate", "Valheim"));
    }

    private static string UserHome()
    {
        var home = Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrWhiteSpace(home))
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
            throw new InvalidOperationException("The current user's home directory is unavailable.");
        return home;
    }
}
