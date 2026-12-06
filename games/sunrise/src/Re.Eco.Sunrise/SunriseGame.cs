using System.Text.Json;

namespace Re.Eco.Sunrise;

/// <summary>The installed Sunrise files one direct Play starts: the game binary, the prepared
/// resources it reads, and the folder that is its SUNRISE_HOME.</summary>
public sealed record SunriseGameInstallation(
    string VersionTag,
    string BaseVersion,
    string VersionDirectory,
    string Executable,
    string ResourcesDirectory,
    string Home,
    string GameVersion,
    string SessionDirectory);

/// <summary>Resolves an installed Sunrise version into the files a direct Play starts.</summary>
public interface ISunriseGames
{
    /// <summary>Locates the installed game files for one instance and version tag.</summary>
    SunriseGameInstallation Locate(SunriseInstance instance, string versionTag);
}

/// <summary>A Sunrise install is missing the files a direct Play needs.</summary>
public sealed class SunriseGameException : SunriseLauncherException
{
    /// <summary>Creates a direct-launch failure with the command that repairs it.</summary>
    public SunriseGameException(string message) : base(message)
    {
    }
}

/// <summary>Reads rl's installed-version layout. Installation and preparation leave the files this
/// type validates; a native build keeps its resources in its base version's folder, so the layout
/// follows <c>native-mods.json</c> exactly as Sunrise's own Play does.</summary>
public sealed class SunriseGameLocator : ISunriseGames
{
    private readonly string _dataRoot;
    private readonly string _sessionHome;

    /// <summary>Creates a locator over the product's default Sunrise data folder.</summary>
    public SunriseGameLocator()
        : this(null, null)
    {
    }

    /// <summary>Creates a locator over explicit roots; production passes rl's layout.</summary>
    public SunriseGameLocator(string? dataRoot, string? gameHome = null)
    {
        _dataRoot = string.IsNullOrWhiteSpace(dataRoot)
            ? DefaultDataRoot()
            : Path.GetFullPath(dataRoot.Trim());
        _sessionHome = string.IsNullOrWhiteSpace(gameHome)
            ? DefaultGameHome()
            : Path.GetFullPath(gameHome.Trim());
    }

    /// <summary>The product Sunrise data folder: <c>XDG_DATA_HOME/rook/sunrise</c>.</summary>
    public static string DefaultDataRoot()
    {
        var data = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            return Path.Combine(data, "rook",
            "sunrise");

        var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        return Path.Combine(
            string.IsNullOrWhiteSpace(xdg) ? Path.Combine(Home(), ".local", "share") : xdg,
            "rook",
            "sunrise");
    }

    /// <summary>The game's default home: <c>SUNRISE_HOME</c>, else the product's
    /// <c>rook/sunrise/game</c> folder.</summary>
    public static string DefaultGameHome()
    {
        var configured = Environment.GetEnvironmentVariable("SUNRISE_HOME");
        if (!string.IsNullOrWhiteSpace(configured))
            return Path.GetFullPath(configured.Trim());

        var data = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            return Path.Combine(data, "rook",
            "sunrise", "game");

        var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        return Path.Combine(
            string.IsNullOrWhiteSpace(xdg) ? Path.Combine(Home(), ".local", "share") : xdg,
            "rook",
            "sunrise",
            "game");
    }

    /// <inheritdoc />
    public SunriseGameInstallation Locate(SunriseInstance instance, string versionTag)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var tag = (versionTag ?? string.Empty).Trim();
        if (tag.Length == 0)
            throw new SunriseGameException(
                "No Sunrise version is selected. Install one with: rl sunrise install "
                + "--allow-network --allow-write");

        if (tag is "." or ".."
            || tag.IndexOf(Path.DirectorySeparatorChar) >= 0
            || tag.IndexOf(Path.AltDirectorySeparatorChar) >= 0)
        {
            throw new SunriseGameException(
                $"The selected record has an unusable version tag '{tag}'; refusing to resolve it as a path.");
        }

        var versionDir = Path.Combine(_dataRoot, "versions", tag);
        RequireInstalled(versionDir, tag);

        var baseTag = NativeBase(versionDir) ?? tag;
        if (!string.Equals(baseTag, tag, StringComparison.Ordinal))
        {
            var baseDir = Path.Combine(_dataRoot, "versions", baseTag);
            RequireInstalled(baseDir, baseTag);
        }

        var baseDirPath = Path.Combine(_dataRoot, "versions", baseTag);
        var gameVersion = GameVersion(baseDirPath, baseTag);
        var resources = Path.Combine(baseDirPath, ".local", "sunrise-client", gameVersion);
        if (!File.Exists(Path.Combine(resources, "sunrise-resources.json")))
        {
            throw new SunriseGameException(
                $"Sunrise {baseTag} is installed but not prepared for {gameVersion}. Prepare it "
                + $"first: rl sunrise prepare --build {baseTag} --allow-network --allow-write");
        }

        var executable = Path.Combine(
            versionDir,
            OperatingSystem.IsWindows() ? "sunrise-client.exe" : "sunrise-client");
        if (!File.Exists(executable))
        {
            throw new SunriseGameException(
                $"Sunrise {tag} has no game binary. Reinstall it: rl sunrise install --build {tag} "
                + "--allow-network --allow-write");
        }

        var home = string.IsNullOrWhiteSpace(instance.Home)
            ? _sessionHome
            : Path.GetFullPath(instance.Home);
        return new SunriseGameInstallation(
            tag,
            baseTag,
            versionDir,
            executable,
            resources,
            home,
            gameVersion,
            Path.Combine(_sessionHome, "sessions"));
    }

    private static void RequireInstalled(string directory, string tag)
    {
        if (!Directory.Exists(directory) || !File.Exists(Path.Combine(directory, ".installed")))
        {
            throw new SunriseGameException(
                $"Sunrise {tag} is not installed. Install it first: rl sunrise install "
                + "--allow-network --allow-write");
        }
    }

    private static string? NativeBase(string versionDir)
    {
        var path = Path.Combine(versionDir, "native-mods.json");
        if (!File.Exists(path))
            return null;

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            var target = root.TryGetProperty("target", out var targetValue)
                ? targetValue.GetString()
                : null;
            if (!string.IsNullOrEmpty(target)
                && !string.Equals(target, "client", StringComparison.Ordinal))
            {
                throw new SunriseGameException(
                    $"Sunrise {Path.GetFileName(versionDir)} is a {target} build, not a playable "
                    + "client. Install a client version.");
            }

            var baseTag = root.TryGetProperty("base", out var baseValue)
                ? baseValue.GetString()
                : null;
            return string.IsNullOrWhiteSpace(baseTag) ? null : baseTag.Trim();
        }
        catch (JsonException exception)
        {
            throw new SunriseGameException(
                $"Sunrise's native build record in {versionDir} is not valid JSON: "
                + exception.Message);
        }
        catch (IOException exception)
        {
            throw new SunriseGameException(
                $"Sunrise's native build record in {versionDir} could not be read: "
                + exception.Message);
        }
    }

    private static string GameVersion(string versionDir, string tag)
    {
        var path = Path.Combine(versionDir, "research-lock.json");
        if (!File.Exists(path))
        {
            throw new SunriseGameException(
                $"Sunrise {tag} has no research-lock.json, so the prepared resources cannot be "
                + $"resolved. Reinstall it: rl sunrise install --build {tag} "
                + "--allow-network --allow-write");
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.TryGetProperty("minecraft", out var minecraft)
                && minecraft.TryGetProperty("version", out var version)
                && version.GetString() is { Length: > 0 } game)
            {
                return game;
            }
        }
        catch (JsonException exception)
        {
            throw new SunriseGameException(
                $"Sunrise {tag}'s research-lock.json is not valid JSON: {exception.Message}");
        }
        catch (IOException exception)
        {
            throw new SunriseGameException(
                $"Sunrise {tag}'s research-lock.json could not be read: {exception.Message}");
        }

        throw new SunriseGameException(
            $"Sunrise {tag}'s research-lock.json does not name its Minecraft version.");
    }

    private static string Home() =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) is { Length: > 0 } home
            ? home
            : Environment.GetEnvironmentVariable("HOME") ?? Environment.CurrentDirectory;
}
