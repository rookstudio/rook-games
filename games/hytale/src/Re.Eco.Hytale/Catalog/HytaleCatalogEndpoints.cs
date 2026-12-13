namespace Re.Eco.Hytale;

/// <summary>The published hosts the Hytale catalogs use. The API hosts serve metadata; the CDN
/// hosts serve the files those APIs point at. Sharing declares these exact prefixes so the
/// platform can ask a person before one import contacts them.</summary>
public static class HytaleCatalogEndpoints
{
    /// <summary>The Modifold public API.</summary>
    public const string ModifoldApi = "https://api.modifold.com";

    /// <summary>The CurseForge v1 API.</summary>
    public const string CurseForgeApi = "https://api.curseforge.com";

    /// <summary>The Modifold download CDN.</summary>
    public const string ModifoldCdn = "https://cdn.modifold.com";

    /// <summary>The CurseForge download CDN.</summary>
    public const string CurseForgeCdn = "https://edge.forgecdn.net";

    /// <summary>The consent prefix for a host: the host root with a trailing slash.</summary>
    public static string Prefix(string host) =>
        host.TrimEnd('/') + "/";
}
