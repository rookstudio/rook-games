using System.Globalization;
using Re.GameKit.Installs;
using Re.Platform;

namespace Re.Eco.Hytale;

/// <summary>Discovers HyPrism roots: the default `Instances` folder, an `InstanceDirectory`
/// override from `Config.json`, and a Windows per-user root when one exists. Instance metadata
/// comes from `Meta.json`.</summary>
internal sealed class HytaleHyprismInstallProvider(IPlatformEnvironment? environment = null)
    : IExternalInstallProvider
{
    public string Id => "hytale-hyprism";

    public string DisplayName => "HyPrism";

    public ExternalInstallProviderResult Discover(
        ExternalInstallContext context,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();

        var candidates = new List<ExternalInstallCandidate>();
        var searched = new List<string>();

        if (context.Root is { } explicitRoot
            && !HytaleDiscoverySupport.LooksLikeGameDirectory(explicitRoot))
        {
            Scan(explicitRoot, candidates, searched);
        }

        Scan(Path.Combine(context.DataHome, "Hyprism"), candidates, searched);
        if (OperatingSystem.IsWindows() && context.LocalAppData is { } local)
            Scan(Path.Combine(local, "Hyprism"), candidates, searched);

        return new ExternalInstallProviderResult(candidates, searched);
    }

    private void Scan(
        string root,
        List<ExternalInstallCandidate> candidates,
        List<string> searched)
    {
        searched.Add(root);
        if (!Directory.Exists(root))
            return;

        var instanceRoots = new List<string> { Path.Combine(root, "Instances") };
        if (HytaleDiscoverySupport.ReadHyprismInstanceRoot(root, environment) is { } configured)
            instanceRoots.Add(configured);

        var java = HytaleDiscoverySupport.FirstJava(
            Path.Combine(root, "Jre"), Path.Combine(root, "jre"));
        foreach (var instanceRoot in instanceRoots.Distinct(StringComparer.Ordinal))
        {
            searched.Add(instanceRoot);
            if (!Directory.Exists(instanceRoot))
                continue;
            foreach (var directory in HytaleDiscoverySupport.InstanceDirectories(instanceRoot))
            {
                var meta = HytaleDiscoverySupport.ReadHyprismMeta(directory);
                var displayName = string.IsNullOrWhiteSpace(meta.Name)
                    ? Path.GetFileName(directory)
                    : meta.Name.Trim();
                var branch = string.IsNullOrWhiteSpace(meta.Branch)
                    ? HytaleDiscoverySupport.BranchFromPath(directory)
                    : meta.Branch.Trim();
                var build = (meta.InstalledVersion > 0 ? meta.InstalledVersion : meta.Version) > 0
                    ? (meta.InstalledVersion > 0 ? meta.InstalledVersion : meta.Version)
                        .ToString(CultureInfo.InvariantCulture)
                    : HytaleDiscoverySupport.BuildOf(directory);
                candidates.Add(HytaleDiscoverySupport.Candidate(
                    Id,
                    DisplayName,
                    "hyprism",
                    "HyPrism",
                    displayName,
                    root,
                    directory,
                    Path.Combine(directory, "UserData"),
                    java,
                    branch,
                    build,
                    meta.VersionName,
                    $"HyPrism instance '{displayName}'; {branch}; {build ?? "unknown build"}"));
            }
        }
    }
}
