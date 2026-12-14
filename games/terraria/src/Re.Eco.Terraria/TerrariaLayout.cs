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
    /// <summary>tModLoader's stable save directory name.</summary>
    public const string StableDirectory = "tModLoader";

    /// <summary>tModLoader's preview-branch save directory name.</summary>
    public const string PreviewDirectory = "tModLoader-preview";

    /// <summary>tModLoader's 1.4.3 legacy save directory name.</summary>
    public const string Legacy143Directory = "tModLoader-1.4.3";

    /// <summary>tModLoader's old 1.3 save directory name.</summary>
    public const string Legacy13Directory = "ModLoader";

    /// <summary>The Steam beta branch key this layout was resolved for, or null for stable.</summary>
    public string? BetaKey { get; init; }

    /// <summary>tModLoader's own worlds. It never reads the vanilla <c>Worlds</c> folder beside
    /// <see cref="DataRoot"/>'s parent, so this launcher does not either.</summary>
    public string Worlds => Path.Combine(TModLoaderRoot, "Worlds");

    /// <summary>tModLoader's own players, separate from the vanilla <c>Players</c> folder.</summary>
    public string Players => Path.Combine(TModLoaderRoot, "Players");

    /// <summary>Discovers the layout for the current user, with explicit roots for tests.</summary>
    public static TerrariaLayout Discover(
        string? home = null,
        string? xdgDataHome = null,
        string? documents = null,
        string? betaKey = null)
    {
        if (OperatingSystem.IsWindows())
        {
            var docs = documents;
            if (string.IsNullOrWhiteSpace(docs))
                docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var data = Path.Combine(docs, "My Games", "Terraria");
            return FromDataRoot(data, betaKey);
        }

        if (OperatingSystem.IsMacOS())
        {
            var userHome = home ?? UserHome();
            var data = Path.Combine(userHome, "Library", "Application Support", "Terraria");
            return FromDataRoot(data, betaKey);
        }

        var xdg = xdgDataHome;
        if (string.IsNullOrWhiteSpace(xdg))
            xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrWhiteSpace(xdg))
            xdg = Path.Combine(home ?? UserHome(), ".local", "share");
        return FromDataRoot(Path.Combine(xdg, "Terraria"), betaKey);
    }

    /// <summary>Builds the stable layout from the shared Terraria data directory.</summary>
    public static TerrariaLayout FromDataRoot(string dataRoot) =>
        FromDataRoot(dataRoot, betaKey: null);

    /// <summary>Builds the layout from the shared Terraria data directory and Steam's selected
    /// tModLoader beta branch key. Missing or empty selects the stable directory; unknown keys
    /// throw <see cref="NotSupportedException"/> rather than guessing a save root.</summary>
    public static TerrariaLayout FromDataRoot(string dataRoot, string? betaKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        var data = Path.GetFullPath(dataRoot);
        var tmod = Path.Combine(data, DirectoryName(betaKey));
        var mods = Path.Combine(tmod, "Mods");
        return new TerrariaLayout(data, tmod, mods, Path.Combine(mods, "enabled.json"))
        {
            BetaKey = string.IsNullOrWhiteSpace(betaKey) ? null : betaKey,
        };
    }

    /// <summary>Maps Steam's <c>UserConfig.BetaKey</c> to tModLoader's save directory name.
    /// Stable/default branches have no key; preview branches are <c>preview</c> or
    /// <c>preview-*</c>; legacy branches are <c>1.4.3-legacy</c>, <c>1.3-legacy</c>, or their
    /// numeric names. Any other key is refused explicitly.</summary>
    public static string DirectoryName(string? betaKey)
    {
        if (string.IsNullOrWhiteSpace(betaKey))
            return StableDirectory;

        var key = betaKey.Trim();
        if (key.Equals("preview", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("preview-", StringComparison.OrdinalIgnoreCase))
            return PreviewDirectory;
        if (key.Equals("1.4.3-legacy", StringComparison.OrdinalIgnoreCase)
            || key.Equals("1.4.3", StringComparison.OrdinalIgnoreCase))
            return Legacy143Directory;
        if (key.Equals("1.3-legacy", StringComparison.OrdinalIgnoreCase)
            || key.Equals("1.3", StringComparison.OrdinalIgnoreCase))
            return Legacy13Directory;

        throw new NotSupportedException(
            $"Steam tModLoader beta branch '{key}' has no known save directory. Supported branches "
            + "are stable (no beta key), preview (preview or preview-*), 1.4.3-legacy and "
            + "1.3-legacy; refusing to guess a save root.");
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
