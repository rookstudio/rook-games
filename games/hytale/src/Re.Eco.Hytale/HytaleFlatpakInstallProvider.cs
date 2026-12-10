using Re.GameKit.Installs;

namespace Re.Eco.Hytale;

/// <summary>Discovers the official launcher when it runs as the Linux Flatpak
/// `com.hypixel.HytaleLauncher`. The game layout matches the native official one.</summary>
internal sealed class HytaleFlatpakInstallProvider : IExternalInstallProvider
{
    public string Id => "hytale-flatpak";

    public string DisplayName => "Hytale Flatpak launcher";

    public ExternalInstallProviderResult Discover(
        ExternalInstallContext context,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();

        if (!OperatingSystem.IsLinux())
            return new ExternalInstallProviderResult([], []);

        var root = Path.Combine(
            context.Home,
            ".var",
            "app",
            "com.hypixel.HytaleLauncher",
            "data",
            "Hytale");
        var candidates = HytaleDiscoverySupport.OfficialCandidates(
            Id, DisplayName, root, "flatpak", "Flatpak launcher");
        return new ExternalInstallProviderResult(candidates.ToList(), [root]);
    }
}
