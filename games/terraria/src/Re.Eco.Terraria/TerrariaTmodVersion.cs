namespace Re.Eco.Terraria;

/// <summary>How tModLoader decides whether a published build runs on the installed loader.
/// tModLoader compares the Terraria release stream ("browser version": 1.3, 1.4.3, 1.4.4 or the
/// transitional 1.4.4 builds) and then rejects only a build whose major.minor is newer than the
/// installed loader. An exact-string comparison against the catalog would reject every mod,
/// because the catalog records the loader build (for example <c>2026.6.3.4</c>) while the tModLoader
/// assembly version is Terraria's (<c>1.4.4.9</c>).</summary>
public static class TerrariaTmodVersion
{
    /// <summary>The Terraria release stream a tModLoader build belongs to, mirroring
    /// <c>SocialBrowserModule.GetBrowserVersionNumber</c> in tModLoader. An unreadable version is
    /// <c>unknown</c>, never a guessed stream.</summary>
    public static string BrowserVersion(string? tModLoaderVersion)
    {
        if (!Version.TryParse(tModLoaderVersion, out var version))
            return "unknown";
        if (version < new Version(0, 12))
            return "1.3";
        if (version < new Version(2022, 10))
            return "1.4.3";
        if (version < new Version(2023, 3, 85))
            return "1.4.4-Transitive";
        return "1.4.4";
    }

    /// <summary>Whether a published tModLoader build can load on the installed one. Missing
    /// metadata on either side is unknown, not incompatible, so it stays selectable.</summary>
    public static bool IsCompatible(
        string? publishedTModLoaderVersion,
        string? installedTModLoaderVersion)
    {
        if (string.IsNullOrWhiteSpace(publishedTModLoaderVersion)
            || string.IsNullOrWhiteSpace(installedTModLoaderVersion))
        {
            return true;
        }

        if (!Version.TryParse(publishedTModLoaderVersion, out var published)
            || !Version.TryParse(installedTModLoaderVersion, out var installed))
        {
            return true;
        }

        if (!string.Equals(
                BrowserVersion(publishedTModLoaderVersion),
                BrowserVersion(installedTModLoaderVersion),
                StringComparison.Ordinal))
        {
            return false;
        }

        return MajorMinor(published) <= MajorMinor(installed);
    }

    private static Version MajorMinor(Version version) => new(version.Major, version.Minor);
}
