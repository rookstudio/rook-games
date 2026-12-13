namespace Re.Eco.RimWorld;

/// <summary>The <c>Player.log</c> paths RimWorld and Unity write. RimWorld 1.6 and older use the
/// Unity player log: the configuration root on Windows and Linux, and Unity's per-product
/// <c>Library/Logs</c> directory on macOS. The 1.7 Waylith build writes under
/// <c>&lt;config&gt;/Logs</c>; that path is only declared when the file is actually present, so the
/// launcher never invents a source. A diagnostic read is a plain bounded file tail and never
/// touches the game process.</summary>
public static class RimWorldLogs
{
    /// <summary>Every <c>Player.log</c> (or <c>Player-prev.log</c>) candidate for one install, in
    /// preference order. A caller must still confirm the file exists before declaring it.</summary>
    public static IReadOnlyList<string> Candidates(
        RimWorldInstall install,
        string? home,
        RimWorldPlatform platform,
        bool previous = false)
    {
        if (!install.Found)
            return [];
        var name = previous ? "Player-prev.log" : "Player.log";
        var paths = new List<string>(4);
        AddCandidate(paths, Path.Combine(install.ConfigDir, name));
        AddCandidate(paths, Path.Combine(install.ConfigDir, "Logs", name));
        if (platform == RimWorldPlatform.MacOS)
        {
            var userHome = string.IsNullOrWhiteSpace(home)
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                : home;
            if (!string.IsNullOrWhiteSpace(userHome))
            {
                AddCandidate(paths, Path.Combine(
                    userHome,
                    "Library",
                    "Logs",
                    "Ludeon Studios",
                    "RimWorld by Ludeon Studios",
                    name));
            }
        }
        return paths;
    }

    private static void AddCandidate(List<string> paths, string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            if (!paths.Contains(full, StringComparer.Ordinal))
                paths.Add(full);
        }
        catch (Exception exception) when (exception is ArgumentException
            or PathTooLongException
            or NotSupportedException)
        {
            // A malformed candidate is not a source.
        }
    }
}
