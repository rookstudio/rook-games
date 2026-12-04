using System.Globalization;
using System.Text.Json;

namespace Re.Eco.Hytale;

/// <summary>Finds Hytale game trees and their bundled runtimes without writing anything. It knows
/// the official launcher's native and Flatpak layouts, HyPrism instances and hrs-launcher trees,
/// plus one explicit root or game directory for a custom deployment.</summary>
public sealed class HytaleDiscovery(HytaleDiscoveryOptions? options = null)
{
    private readonly HytaleDiscoveryOptions _options = options ?? new();

    /// <summary>Reads every known root and returns the candidates in deterministic order.</summary>
    public HytaleDiscoveryReport Discover() => new DiscoveryRun(_options).Execute();

    /// <summary>Describes one explicit game directory with the same layout inference discovery
    /// uses, or null when the directory does not exist.</summary>
    public HytaleInstallCandidate? DescribeGameDirectory(string gameDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        var full = Path.GetFullPath(gameDirectory.Trim());
        if (!Directory.Exists(full))
            return null;
        var report = new DiscoveryRun(new HytaleDiscoveryOptions(
            GameDirectory: full,
            UserDataDirectory: _options.UserDataDirectory,
            JavaExecutable: _options.JavaExecutable,
            Home: _options.Home,
            XdgDataHome: _options.XdgDataHome,
            AppData: _options.AppData,
            LocalAppData: _options.LocalAppData)).Execute();
        return report.Installations.FirstOrDefault(item => string.Equals(
            item.GameDirectory, full, StringComparison.Ordinal));
    }

    private sealed class DiscoveryRun(HytaleDiscoveryOptions options)
    {
        private readonly List<HytaleInstallCandidate> _found = [];
        private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
        private readonly List<string> _searched = [];

        public HytaleDiscoveryReport Execute()
        {
            if (Normalize(options.GameDirectory) is { } explicitGame)
            {
                _searched.Add(explicitGame);
                AddCustom(explicitGame);
            }

            var explicitRoot = Normalize(options.Root);
            if (explicitRoot is not null)
            {
                _searched.Add(explicitRoot);
                if (LooksLikeGameDirectory(explicitRoot))
                {
                    AddCustom(explicitRoot);
                }
                else
                {
                    AddOfficial(explicitRoot, "official", "Hytale launcher");
                    AddHrs(explicitRoot, "hrs", "hrs-launcher");
                    AddHyprism(explicitRoot);
                }
            }

            var home = Home(options);
            var data = DataHome(options, home);
            AddOfficial(Path.Combine(data, "Hytale"), "official", "Official launcher");
            AddHyprism(Path.Combine(data, "Hyprism"));
            AddHrs(Path.Combine(data, "hrs-launcher"), "hrs", "hrs-launcher");
            if (OperatingSystem.IsWindows())
            {
                var local = LocalDataHome(options);
                AddHyprism(Path.Combine(local, "Hyprism"));
                AddHrs(Path.Combine(local, "hrs-launcher"), "hrs", "hrs-launcher");
            }

            if (OperatingSystem.IsLinux())
            {
                AddOfficial(
                    Path.Combine(
                        home,
                        ".var",
                        "app",
                        "com.hypixel.HytaleLauncher",
                        "data",
                        "Hytale"),
                    "flatpak",
                    "Flatpak launcher");
            }

            return new HytaleDiscoveryReport(
                _found,
                _searched.Distinct(StringComparer.Ordinal).ToArray(),
                explicitRoot);
        }

        private void AddOfficial(string? root, string kind, string label)
        {
            if (root is null)
                return;
            _searched.Add(root);
            var install = Path.Combine(root, "install");
            if (!Directory.Exists(install))
                return;

            foreach (var branchDirectory in BranchDirectories(install))
            {
                var gameDirectory = PickGame(Path.Combine(branchDirectory, "package", "game"));
                if (gameDirectory is null)
                    continue;
                var branch = Path.GetFileName(branchDirectory);
                Add(
                    kind,
                    label,
                    "Hytale",
                    root,
                    gameDirectory,
                    Path.Combine(root, "UserData"),
                    branch,
                    BuildOf(gameDirectory),
                    null,
                    JavaForOfficial(root, branch),
                    $"{label}; {branch}; {BuildLabel(gameDirectory)}");
            }
        }

        private void AddHrs(string? root, string kind, string label)
        {
            if (root is null)
                return;
            _searched.Add(root);
            if (!Directory.Exists(root))
                return;

            foreach (var branchDirectory in BranchDirectories(root))
            {
                var gameDirectory = PickGame(Path.Combine(branchDirectory, "package", "game"));
                if (gameDirectory is null)
                    continue;
                var branch = Path.GetFileName(branchDirectory);
                Add(
                    kind,
                    label,
                    "Hytale",
                    root,
                    gameDirectory,
                    Path.Combine(root, "UserData"),
                    branch,
                    BuildOf(gameDirectory),
                    null,
                    FirstJava(Path.Combine(root, "jre"), Path.Combine(root, "Jre")),
                    $"{label}; {branch}; {BuildLabel(gameDirectory)}");
            }
        }

        private void AddHyprism(string? root)
        {
            if (root is null)
                return;
            _searched.Add(root);
            if (!Directory.Exists(root))
                return;

            var instanceRoots = new List<string> { Path.Combine(root, "Instances") };
            if (ReadHyprismInstanceRoot(root) is { } configured)
                instanceRoots.Add(configured);

            var java = FirstJava(Path.Combine(root, "Jre"), Path.Combine(root, "jre"));
            foreach (var instanceRoot in instanceRoots.Distinct(StringComparer.Ordinal))
            {
                _searched.Add(instanceRoot);
                if (!Directory.Exists(instanceRoot))
                    continue;
                foreach (var directory in InstanceDirectories(instanceRoot))
                {
                    var meta = ReadHyprismMeta(directory);
                    var displayName = string.IsNullOrWhiteSpace(meta.Name)
                        ? Path.GetFileName(directory)
                        : meta.Name.Trim();
                    var branch = string.IsNullOrWhiteSpace(meta.Branch)
                        ? BranchFromPath(directory)
                        : meta.Branch.Trim();
                    var build = (meta.InstalledVersion > 0 ? meta.InstalledVersion : meta.Version) > 0
                        ? (meta.InstalledVersion > 0 ? meta.InstalledVersion : meta.Version)
                            .ToString(CultureInfo.InvariantCulture)
                        : BuildOf(directory);
                    Add(
                        "hyprism",
                        "HyPrism",
                        displayName,
                        root,
                        directory,
                        Path.Combine(directory, "UserData"),
                        branch,
                        build,
                        meta.VersionName,
                        java,
                        $"HyPrism instance '{displayName}'; {branch}; {build ?? "unknown build"}");
                }
            }
        }

        private void AddCustom(string gameDirectory)
        {
            var directory = Path.GetFullPath(gameDirectory);
            var (root, branch, build) = InferLayout(directory);
            var instanceLayout = HasSegment(directory, "Instances");
            var userData = options.UserDataDirectory
                ?? (instanceLayout
                    ? Path.Combine(directory, "UserData")
                    : root is null
                        ? null
                        : Path.Combine(root, "UserData"));
            var java = options.JavaExecutable
                ?? (root is null
                    ? null
                    : instanceLayout
                        ? FirstJava(Path.Combine(root, "Jre"), Path.Combine(root, "jre"))
                        : JavaForBranch(root, branch));
            const string kind = "custom";
            var label = root is null ? "Custom Hytale tree" : "Hytale tree";
            Add(
                kind,
                label,
                Path.GetFileName(directory) is { Length: > 0 } name ? name : "Hytale",
                root ?? string.Empty,
                directory,
                userData,
                branch,
                build,
                null,
                java,
                $"Explicit game directory; {branch}; {build ?? "unknown build"}");
        }

        private static bool HasSegment(string path, string segment)
        {
            var segments = path.Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries);
            return segments.Any(value => string.Equals(value, segment, StringComparison.OrdinalIgnoreCase));
        }

        private void Add(
            string kind,
            string label,
            string displayName,
            string root,
            string gameDirectory,
            string? userDataDirectory,
            string branch,
            string? build,
            string? versionName,
            string? javaExecutable,
            string detail)
        {
            var fullGame = Path.GetFullPath(gameDirectory);
            if (!_seen.Add(fullGame))
                return;
            var baseId = kind == "hyprism"
                ? $"hyprism-{HytaleIds.Slug(displayName)}"
                : kind;
            var id = HytaleIds.Unique(
                baseId,
                candidate => _found.Any(item =>
                    string.Equals(item.Id, candidate, StringComparison.Ordinal)));
            _found.Add(new HytaleInstallCandidate(
                id,
                kind,
                label,
                displayName,
                root,
                fullGame,
                HytaleLayout.ClientExecutable(fullGame),
                HytaleLayout.AssetsDirectory(fullGame),
                HytaleLayout.AssetsArchive(fullGame),
                Normalize(options.UserDataDirectory) ?? Normalize(userDataDirectory),
                string.IsNullOrWhiteSpace(branch) ? "release" : branch,
                build,
                versionName,
                Normalize(options.JavaExecutable) ?? Normalize(javaExecutable),
                detail));
        }

        private static IEnumerable<string> BranchDirectories(string root)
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

        private static string? PickGame(string gameRoot)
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

        private static string? BuildOf(string gameDirectory)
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

        private static string BuildLabel(string gameDirectory) =>
            BuildOf(gameDirectory) ?? "latest";

        private static string? JavaForOfficial(string root, string branch) =>
            FirstJava(
                Path.Combine(root, "install", branch, "package", "jre", "latest"),
                Path.Combine(root, "install", branch, "package", "jre", "latest", "Contents", "Home"),
                Path.Combine(root, "jre"),
                Path.Combine(root, "Jre"));

        private static string? JavaForBranch(string root, string branch) =>
            FirstJava(
                Path.Combine(root, "install", branch, "package", "jre", "latest"),
                Path.Combine(root, "install", branch, "package", "jre", "latest", "Contents", "Home"),
                Path.Combine(root, "jre"),
                Path.Combine(root, "Jre"));

        private static string? FirstJava(params string[] homes)
        {
            foreach (var home in homes)
            {
                var executable = HytaleLayout.JavaIn(home);
                if (File.Exists(executable))
                    return executable;
            }

            return null;
        }

        private static string? ReadHyprismInstanceRoot(string root)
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
                    value = Environment.ExpandEnvironmentVariables(value.Trim());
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

        private static IEnumerable<string> InstanceDirectories(string root)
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

        private sealed record HyprismMeta(
            string? Name,
            string? Branch,
            int Version,
            string? VersionName,
            int InstalledVersion);

        private static HyprismMeta ReadHyprismMeta(string instanceDirectory)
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

        private static string BranchFromPath(string directory)
        {
            var parent = Path.GetFileName(Path.GetDirectoryName(directory));
            return string.Equals(parent, "pre-release", StringComparison.OrdinalIgnoreCase)
                ? "pre-release"
                : "release";
        }

        private static (string? Root, string Branch, string? Build) InferLayout(string gameDirectory)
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

        private static bool LooksLikeGameDirectory(string path) =>
            Directory.Exists(path)
            && (Directory.Exists(Path.Combine(path, "Client"))
                || File.Exists(HytaleLayout.ClientExecutable(path)));

        private static string? Normalize(string? value) =>
            string.IsNullOrWhiteSpace(value) ? null : Path.GetFullPath(value.Trim());

        private static string Home(HytaleDiscoveryOptions options)
        {
            if (!string.IsNullOrWhiteSpace(options.Home))
                return Path.GetFullPath(options.Home.Trim());
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(profile))
                return profile;
            return Environment.GetEnvironmentVariable("HOME") ?? Environment.CurrentDirectory;
        }

        private static string LocalDataHome(HytaleDiscoveryOptions options)
        {
            if (!string.IsNullOrWhiteSpace(options.LocalAppData))
                return Path.GetFullPath(options.LocalAppData.Trim());
            var local = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(local))
                return local;
            return DataHome(options, Home(options));
        }

        private static string DataHome(HytaleDiscoveryOptions options, string home)
        {
            if (!string.IsNullOrWhiteSpace(options.XdgDataHome))
                return Path.GetFullPath(options.XdgDataHome.Trim());
            var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (!string.IsNullOrWhiteSpace(xdg))
                return Path.GetFullPath(xdg.Trim());
            if (OperatingSystem.IsWindows())
            {
                if (!string.IsNullOrWhiteSpace(options.AppData))
                    return Path.GetFullPath(options.AppData.Trim());
                var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (!string.IsNullOrWhiteSpace(appData))
                    return appData;
            }
            if (OperatingSystem.IsMacOS())
                return Path.Combine(home, "Library", "Application Support");
            return Path.Combine(home, ".local", "share");
        }
    }
}
