using Re.GameKit.Installs;

namespace Re.Eco.Hytale;

/// <summary>Finds Hytale game trees and their bundled runtimes without writing anything. It knows
/// the official launcher's native and Flatpak layouts, HyPrism instances and hrs-launcher trees,
/// plus one explicit root or game directory for a custom deployment. The launcher-specific work
/// lives in one install provider per family; this type only composes them and maps neutral
/// evidence to Hytale candidates.</summary>
public sealed class HytaleDiscovery(HytaleDiscoveryOptions? options = null)
{
    private readonly HytaleDiscoveryOptions _options = options ?? new();

    private IExternalInstallProvider[] Providers =>
    [
        new HytaleCustomInstallProvider(),
        new HytaleOfficialInstallProvider(),
        new HytaleHyprismInstallProvider(_options.Environment),
        new HytaleHrsInstallProvider(),
        new HytaleFlatpakInstallProvider(),
    ];

    /// <summary>Reads every known root and returns the candidates in deterministic order.</summary>
    public HytaleDiscoveryReport Discover()
    {
        var options = _options;
        var home = HytaleDiscoverySupport.Home(options);
        var data = HytaleDiscoverySupport.DataHome(options, home);
        var local = OperatingSystem.IsWindows()
            ? HytaleDiscoverySupport.LocalDataHome(options)
            : null;
        var context = new ExternalInstallContext(
            HytaleDiscoverySupport.GameId,
            home,
            data,
            local,
            HytaleDiscoverySupport.Normalize(options.Root),
            HytaleDiscoverySupport.Normalize(options.GameDirectory),
            HytaleDiscoverySupport.Normalize(options.UserDataDirectory),
            HytaleDiscoverySupport.Normalize(options.JavaExecutable));
        var report = ExternalInstallDiscovery.Discover(Providers, context);
        return new HytaleDiscoveryReport(
            Map(context, report.Candidates),
            report.Searched,
            context.Root);
    }

    /// <summary>Describes one explicit game directory with the same layout inference discovery
    /// uses, or null when the directory does not exist.</summary>
    public HytaleInstallCandidate? DescribeGameDirectory(string gameDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        var full = Path.GetFullPath(gameDirectory.Trim());
        if (!Directory.Exists(full))
            return null;
        var report = new HytaleDiscovery(new HytaleDiscoveryOptions(
            GameDirectory: full,
            UserDataDirectory: _options.UserDataDirectory,
            JavaExecutable: _options.JavaExecutable,
            Home: _options.Home,
            XdgDataHome: _options.XdgDataHome,
            AppData: _options.AppData,
            LocalAppData: _options.LocalAppData,
            Environment: _options.Environment)).Discover();
        return report.Installations.FirstOrDefault(item => string.Equals(
            item.GameDirectory, full, StringComparison.Ordinal));
    }

    private static IReadOnlyList<HytaleInstallCandidate> Map(
        ExternalInstallContext context,
        IReadOnlyList<ExternalInstallCandidate> candidates)
    {
        var found = new List<HytaleInstallCandidate>(candidates.Count);
        foreach (var candidate in candidates)
        {
            var gameDirectory = candidate.GameDirectory;
            var id = HytaleIds.Unique(
                candidate.InstallId,
                existing => found.Any(item => string.Equals(
                    item.Id, existing, StringComparison.Ordinal)));
            var branch = string.IsNullOrWhiteSpace(candidate.Branch)
                ? "release"
                : candidate.Branch;
            var build = candidate.Build;
            var versionName = candidate.VersionName;
            // A launcher-owned marker is stronger evidence than a `latest` directory name: it
            // records the numeric build and display version the last install or patch produced.
            var marker = HytaleClientMarker.TryReadFor(gameDirectory);
            if (marker is not null
                && string.Equals(marker.Patchline, branch, StringComparison.OrdinalIgnoreCase))
            {
                versionName = marker.Version;
                if (marker.Build is { } number)
                    build = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            found.Add(new HytaleInstallCandidate(
                id,
                Fact(candidate, HytaleInstallFacts.Kind, FallbackKind(candidate)),
                Fact(candidate, HytaleInstallFacts.Label, candidate.DisplayName),
                candidate.DisplayName,
                candidate.RootDirectory,
                gameDirectory,
                HytaleLayout.ClientExecutable(gameDirectory),
                HytaleLayout.AssetsDirectory(gameDirectory),
                HytaleLayout.AssetsArchive(gameDirectory),
                context.UserDataDirectory
                    ?? HytaleDiscoverySupport.Normalize(candidate.UserDataDirectory),
                branch,
                build,
                versionName,
                context.RuntimeExecutable
                    ?? HytaleDiscoverySupport.Normalize(candidate.RuntimeExecutable),
                Fact(candidate, HytaleInstallFacts.Detail, candidate.DisplayName)));
        }

        return found;
    }

    private static string FallbackKind(ExternalInstallCandidate candidate) =>
        candidate.InstallId.StartsWith("hyprism-", StringComparison.Ordinal)
            ? "hyprism"
            : candidate.InstallId;

    private static string Fact(
        ExternalInstallCandidate candidate,
        string key,
        string fallback) =>
        candidate.Facts is { } facts
        && facts.TryGetValue(key, out var value)
        && !string.IsNullOrWhiteSpace(value)
            ? value
            : fallback;
}
