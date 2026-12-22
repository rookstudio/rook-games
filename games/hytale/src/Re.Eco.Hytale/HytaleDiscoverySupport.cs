using System.Globalization;
using System.Text.Json;
using Re.GameKit.Installs;
using Re.Platform;

namespace Re.Eco.Hytale;

/// <summary>Fact keys a Hytale install provider puts on an <see cref="ExternalInstallCandidate"/>
/// so the game module can map neutral evidence back to its own candidate shape.</summary>
internal static class HytaleInstallFacts
{
    public const string Kind = "kind";
    public const string Label = "label";
    public const string Detail = "detail";
}

/// <summary>The HyPrism instance metadata discovery reads from `Meta.json`.</summary>
internal sealed record HyprismMeta(
    string? Name,
    string? Branch,
    int Version,
    string? VersionName,
    int InstalledVersion);

/// <summary>Read-only path rules and layout probes shared by every Hytale install provider. It
/// knows the official/Flatpak/hrs branch layout, HyPrism metadata and the custom tree inference;
/// providers only decide which roots belong to their launcher.</summary>
internal static class HytaleDiscoverySupport
{
    public const string GameId = "hytale";

    public static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : Path.GetFullPath(value.Trim());

    public static string Home(HytaleDiscoveryOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.Home))
            return Path.GetFullPath(options.Home.Trim());
        if (options.Environment is { } environment)
        {
            var platformProfile = environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(platformProfile))
                return platformProfile;
            return environment.GetEnvironmentVariable("HOME") ?? Environment.CurrentDirectory;
        }
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(profile))
            return profile;
        return Environment.GetEnvironmentVariable("HOME") ?? Environment.CurrentDirectory;
    }

    public static string LocalDataHome(HytaleDiscoveryOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.LocalAppData))
            return Path.GetFullPath(options.LocalAppData.Trim());
        var platformLocal = options.Environment is { } localEnvironment
            ? localEnvironment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(platformLocal))
            return platformLocal;
        return DataHome(options, Home(options));
    }

    public static string DataHome(HytaleDiscoveryOptions options, string home)
    {
        if (!string.IsNullOrWhiteSpace(options.XdgDataHome))
            return Path.GetFullPath(options.XdgDataHome.Trim());
        var xdg = options.Environment is { } environment
            ? environment.GetEnvironmentVariable("XDG_DATA_HOME")
            : Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (!string.IsNullOrWhiteSpace(xdg))
            return Path.GetFullPath(xdg.Trim());
        if (OperatingSystem.IsWindows())
        {
            if (!string.IsNullOrWhiteSpace(options.AppData))
                return Path.GetFullPath(options.AppData.Trim());
            var appData = options.Environment is { } windowsEnvironment
                ? windowsEnvironment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
                : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrWhiteSpace(appData))
                return appData;
        }
        if (OperatingSystem.IsMacOS())
            return Path.Combine(home, "Library", "Application Support");
        return Path.Combine(home, ".local", "share");
    }

    /// <summary>Branches under an official `install` folder or an hrs-launcher root, release and
    /// pre-release first and everything else in ordinal order.</summary>
    public static IEnumerable<string> BranchDirectories(string root)
    {
        IEnumerable<string> directories;
        try
        {
            directories = Directory.GetDirectories(root);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var directory in directories
            .OrderBy(Rank)
            .ThenBy(path => path, StringComparer.Ordinal))
        {
            var name = Path.GetFileName(directory);
            if (string.Equals(name, "launcher", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "jre", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "sig", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            yield return directory;
        }
    }

    private static int Rank(string directory)
    {
        var name = Path.GetFileName(directory);
        if (string.Equals(name, "release", StringComparison.OrdinalIgnoreCase))
            return 0;
        if (string.Equals(name, "pre-release", StringComparison.OrdinalIgnoreCase))
            return 1;
        return 2;
    }

    public static string? PickGame(string gameRoot)
    {
        if (!Directory.Exists(gameRoot))
            return null;
        var latest = Path.Combine(gameRoot, "latest");
        if (Directory.Exists(latest))
            return latest;

        var versions = new List<(int Number, string Path)>();
        foreach (var directory in Directory.GetDirectories(gameRoot))
        {
            var name = Path.GetFileName(directory);
            if (int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                versions.Add((number, directory));
        }

        return versions.Count == 0
            ? null
            : versions.OrderByDescending(item => item.Number)
                .Select(item => item.Path)
                .First();
    }

    public static string? BuildOf(string gameDirectory)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(gameDirectory));
        if (!string.Equals(name, "latest", StringComparison.OrdinalIgnoreCase))
            return name;

        try
        {
            var target = Directory.ResolveLinkTarget(gameDirectory, returnFinalTarget: true);
            return target is null ? null : Path.GetFileName(Path.TrimEndingDirectorySeparator(target.FullName));
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static string BuildLabel(string gameDirectory) => BuildOf(gameDirectory) ?? "latest";

    public static string? JavaForOfficial(string root, string branch) =>
        FirstJava(
            Path.Combine(root, "install", branch, "package", "jre", "latest"),
            Path.Combine(root, "install", branch, "package", "jre", "latest", "Contents", "Home"),
            Path.Combine(root, "jre"),
            Path.Combine(root, "Jre"));

    public static string? JavaForBranch(string root, string branch) =>
        FirstJava(
            Path.Combine(root, "install", branch, "package", "jre", "latest"),
            Path.Combine(root, "install", branch, "package", "jre", "latest", "Contents", "Home"),
            Path.Combine(root, "jre"),
            Path.Combine(root, "Jre"));

    public static string? FirstJava(params string[] homes)
    {
        foreach (var home in homes)
        {
            var executable = HytaleLayout.JavaIn(home);
            if (File.Exists(executable))
                return executable;
        }

        return null;
    }

    public static string? ReadHyprismInstanceRoot(string root, IPlatformEnvironment? optionsEnvironment = null)
    {
        foreach (var name in new[] { "Config.json", "config.json" })
        {
            var path = Path.Combine(root, name);
            if (!File.Exists(path))
                continue;
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                if (!TryString(document.RootElement, out var value, "InstanceDirectory")
                    || string.IsNullOrWhiteSpace(value))
                {
                    return null;
                }
                value = optionsEnvironment is { } platform
                    ? platform.ExpandEnvironmentVariables(value.Trim())
                    : Environment.ExpandEnvironmentVariables(value.Trim());
                return Path.IsPathRooted(value)
                    ? Path.GetFullPath(value)
                    : Path.GetFullPath(Path.Combine(root, value));
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or JsonException)
            {
                return null;
            }
        }

        return null;
    }

    public static IEnumerable<string> InstanceDirectories(string root)
    {
        IEnumerable<string> children;
        try
        {
            children = Directory.GetDirectories(root);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var child in children.OrderBy(path => path, StringComparer.Ordinal))
        {
            var name = Path.GetFileName(child);
            if (string.Equals(name, "release", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "pre-release", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var nested in InstanceDirectories(child))
                    yield return nested;
                continue;
            }

            if (File.Exists(Path.Combine(child, "Meta.json"))
                || File.Exists(Path.Combine(child, "meta.json"))
                || Directory.Exists(Path.Combine(child, "Client"))
                || Directory.Exists(Path.Combine(child, "game", "Client")))
            {
                yield return child;
            }
        }
    }

    public static HyprismMeta ReadHyprismMeta(string instanceDirectory)
    {
        foreach (var name in new[] { "Meta.json", "meta.json" })
        {
            var path = Path.Combine(instanceDirectory, name);
            if (!File.Exists(path))
                continue;
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                var root = document.RootElement;
                return new HyprismMeta(
                    TryString(root, out var displayName, "Name") ? displayName : null,
                    TryString(root, out var branch, "Branch") ? branch : null,
                    TryInt(root, out var version, "Version") ? version : 0,
                    TryString(root, out var versionName, "VersionName") ? versionName : null,
                    TryInt(root, out var installed, "InstalledVersion") ? installed : 0);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or JsonException)
            {
                return new HyprismMeta(null, null, 0, null, 0);
            }
        }

        return new HyprismMeta(null, null, 0, null, 0);
    }

    private static bool TryString(JsonElement element, out string? value, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            value = null;
            return false;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.String)
            {
                value = property.Value.GetString();
                return true;
            }
        }

        value = null;
        return false;
    }

    private static bool TryInt(JsonElement element, out int value, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            value = 0;
            return false;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                continue;
            if (property.Value.ValueKind == JsonValueKind.Number
                && property.Value.TryGetInt32(out value))
            {
                return true;
            }
        }

        value = 0;
        return false;
    }

    public static string BranchFromPath(string directory)
    {
        var parent = Path.GetFileName(Path.GetDirectoryName(directory));
        return string.Equals(parent, "pre-release", StringComparison.OrdinalIgnoreCase)
            ? "pre-release"
            : "release";
    }

    public static (string? Root, string Branch, string? Build) InferLayout(string gameDirectory)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory));
        var segments = full.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        var gameIndex = Array.FindLastIndex(
            segments,
            segment => string.Equals(segment, "game", StringComparison.OrdinalIgnoreCase));
        var branch = "release";
        string? build = null;
        if (gameIndex >= 2
            && string.Equals(segments[gameIndex - 1], "package", StringComparison.OrdinalIgnoreCase))
        {
            branch = segments[gameIndex - 2];
        }
        if (gameIndex >= 0 && gameIndex < segments.Length - 1)
        {
            var version = segments[^1];
            build = string.Equals(version, "latest", StringComparison.OrdinalIgnoreCase)
                ? null
                : version;
        }

        var root = FindRootBefore(segments, "install")
            ?? FindRootBefore(segments, "Instances");
        if (root is null
            && gameIndex >= 2
            && string.Equals(segments[gameIndex - 1], "package", StringComparison.OrdinalIgnoreCase))
        {
            root = Join(segments, gameIndex - 2);
        }
        return (root, branch, build);
    }

    private static string? FindRootBefore(string[] segments, string marker)
    {
        var index = Array.FindLastIndex(
            segments,
            segment => string.Equals(segment, marker, StringComparison.OrdinalIgnoreCase));
        return index > 0 ? Join(segments, index) : null;
    }

    private static string Join(string[] segments, int length)
    {
        var value = string.Join(Path.DirectorySeparatorChar, segments, 0, length);
        if (segments.Length > 0 && segments[0].EndsWith(':'))
            return value + Path.DirectorySeparatorChar;
        return Path.DirectorySeparatorChar + value;
    }

    public static bool LooksLikeGameDirectory(string path) =>
        Directory.Exists(path)
        && (Directory.Exists(Path.Combine(path, "Client"))
            || File.Exists(HytaleLayout.ClientExecutable(path)));

    public static bool HasSegment(string path, string segment)
    {
        var segments = path.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        return segments.Any(value => string.Equals(value, segment, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Official and Flatpak share the same `install/&lt;branch&gt;/package/game` layout;
    /// only their root and labels differ.</summary>
    public static IEnumerable<ExternalInstallCandidate> OfficialCandidates(
        string providerId,
        string providerName,
        string root,
        string kind,
        string label)
    {
        var install = Path.Combine(root, "install");
        if (!Directory.Exists(install))
            yield break;

        foreach (var branchDirectory in BranchDirectories(install))
        {
            var gameDirectory = PickGame(Path.Combine(branchDirectory, "package", "game"));
            if (gameDirectory is null)
                continue;
            var branch = Path.GetFileName(branchDirectory);
            var build = BuildOf(gameDirectory);
            yield return Candidate(
                providerId,
                providerName,
                kind,
                label,
                "Hytale",
                root,
                gameDirectory,
                Path.Combine(root, "UserData"),
                JavaForOfficial(root, branch),
                branch,
                build,
                null,
                $"{label}; {branch}; {BuildLabel(gameDirectory)}");
        }
    }

    /// <summary>hrs-launcher keeps branches directly under its root.</summary>
    public static IEnumerable<ExternalInstallCandidate> HrsCandidates(
        string providerId,
        string providerName,
        string root)
    {
        if (!Directory.Exists(root))
            yield break;

        foreach (var branchDirectory in BranchDirectories(root))
        {
            var gameDirectory = PickGame(Path.Combine(branchDirectory, "package", "game"));
            if (gameDirectory is null)
                continue;
            var branch = Path.GetFileName(branchDirectory);
            yield return Candidate(
                providerId,
                providerName,
                "hrs",
                "hrs-launcher",
                "Hytale",
                root,
                gameDirectory,
                Path.Combine(root, "UserData"),
                FirstJava(Path.Combine(root, "jre"), Path.Combine(root, "Jre")),
                branch,
                BuildOf(gameDirectory),
                null,
                $"hrs-launcher; {branch}; {BuildLabel(gameDirectory)}");
        }
    }

    public static ExternalInstallCandidate Candidate(
        string providerId,
        string providerName,
        string kind,
        string label,
        string displayName,
        string root,
        string gameDirectory,
        string? userDataDirectory,
        string? javaExecutable,
        string branch,
        string? build,
        string? versionName,
        string detail) =>
        new(
            providerId,
            providerName,
            GameId,
            kind == "hyprism"
                ? $"hyprism-{HytaleIds.Slug(displayName)}"
                : kind,
            displayName,
            root,
            Path.GetFullPath(gameDirectory),
            userDataDirectory,
            javaExecutable,
            branch,
            build,
            versionName,
            providerId,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [HytaleInstallFacts.Kind] = kind,
                [HytaleInstallFacts.Label] = label,
                [HytaleInstallFacts.Detail] = detail,
            });
}
