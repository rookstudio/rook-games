namespace Re.Eco.Terraria;

/// <summary>The local save and mod layout tModLoader reads. Steam owns the game binaries and the
/// Workshop downloads; this launcher writes only the tModLoader save directory and its
/// <c>Mods/enabled.json</c>.</summary>
public sealed record TerrariaLayout(
    string DataRoot,
    string TModLoaderRoot,
    string Mods,
    string EnabledFile)
{
    /// <summary>tModLoader's own worlds. It never reads the vanilla <c>Worlds</c> folder beside
    /// <see cref="DataRoot"/>'s parent, so this launcher does not either.</summary>
    public string Worlds => Path.Combine(TModLoaderRoot, "Worlds");

    /// <summary>tModLoader's own players, separate from the vanilla <c>Players</c> folder.</summary>
    public string Players => Path.Combine(TModLoaderRoot, "Players");

    /// <summary>Discovers the layout for the current user, with explicit roots for tests.</summary>
    public static TerrariaLayout Discover(
        string? home = null,
        string? xdgDataHome = null,
        string? documents = null)
    {
        if (OperatingSystem.IsWindows())
        {
            var docs = documents;
            if (string.IsNullOrWhiteSpace(docs))
                docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var data = Path.Combine(docs, "My Games", "Terraria");
            return FromDataRoot(data);
        }

        if (OperatingSystem.IsMacOS())
        {
            var userHome = home ?? UserHome();
            var data = Path.Combine(userHome, "Library", "Application Support", "Terraria");
            return FromDataRoot(data);
        }

        var xdg = xdgDataHome;
        if (string.IsNullOrWhiteSpace(xdg))
            xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrWhiteSpace(xdg))
            xdg = Path.Combine(home ?? UserHome(), ".local", "share");
        return FromDataRoot(Path.Combine(xdg, "Terraria"));
    }

    /// <summary>Builds the layout from the shared Terraria data directory.</summary>
    public static TerrariaLayout FromDataRoot(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        var data = Path.GetFullPath(dataRoot);
        var tmod = Path.Combine(data, "tModLoader");
        var mods = Path.Combine(tmod, "Mods");
        return new TerrariaLayout(data, tmod, mods, Path.Combine(mods, "enabled.json"));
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
