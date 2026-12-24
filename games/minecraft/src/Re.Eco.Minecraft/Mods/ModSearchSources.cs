namespace Re.Eco.Minecraft.Mods;

/// <summary>The stable catalog source tokens and display titles Minecraft's content categories
/// and search share. A source token is also the provider id a package selector carries, so the
/// catalog a surface browses and the provider a later plan resolves are named by one value.</summary>
internal static class ModSearchSources
{
    public const string Modrinth = "modrinth";
    public const string CurseForge = "curseforge";

    public const string ModrinthTitle = "Modrinth";
    public const string CurseForgeTitle = "CurseForge";

    /// <summary>The reason a profile lists CurseForge as unavailable when no deployment key or
    /// host credential grant can authenticate its search endpoint.</summary>
    public const string CurseForgeUnavailableReason =
        "CurseForge search needs RELIB_CURSEFORGE_API_KEY.";

    public static string? Normalize(string? source) =>
        string.IsNullOrWhiteSpace(source) ? null : source.Trim().ToLowerInvariant();
}
