namespace Re.Eco.HoYo;

/// <summary>One discovered HoYoPlay launcher executable.</summary>
public sealed record HoYoLauncher(string Path, string Root);

/// <summary>Locates the official HoYoPlay launcher under its documented install roots. It never
/// downloads or installs the launcher; a missing launcher is a named refusal at the command.</summary>
public sealed class HoYoLauncherFinder(
    HoYoDiscovery discovery,
    IHoYoPlatform platform)
{
    private static readonly string[] ExecutableNames = ["HYP.exe", "Launcher.exe"];

    private readonly HoYoDiscovery _discovery =
        discovery ?? throw new ArgumentNullException(nameof(discovery));
    private readonly IHoYoPlatform _platform =
        platform ?? throw new ArgumentNullException(nameof(platform));

    /// <summary>The first executable found, or null when no documented root contains one.</summary>
    public HoYoLauncher? Find()
    {
        foreach (var root in _discovery.LauncherRoots())
        {
            foreach (var name in ExecutableNames)
            {
                var path = Path.Combine(root, name);
                if (File.Exists(path))
                    return new HoYoLauncher(path, root);
            }
        }

        return null;
    }

    /// <summary>True when this host can start the launcher executable at all.</summary>
    public bool Supported => _platform.IsWindows;
}
