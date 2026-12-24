namespace Re.Eco.Minecraft.Mods;

/// <summary>Builds and validates official HTTPS project pages for the supported catalogs. A URL is
/// derived only from a fixed provider host and a catalog id/slug, or accepted from a provider
/// response after checking its host, scheme and path; no caller-supplied address can become a
/// project link.</summary>
internal static class ModProjectUrls
{
    private const string ModrinthHost = "modrinth.com";
    private const string CurseForgeHost = "www.curseforge.com";
    private const string CurseForgeApexHost = "curseforge.com";
    private const string CurseForgeModsPath = "/minecraft/mc-mods/";
    private const int ModsClassId = 6;

    /// <summary>The canonical Modrinth page for an id or slug, or null when the identifier cannot
    /// form a safe single path segment.</summary>
    public static Uri? Modrinth(string? projectId) =>
        TryIdentifier(projectId, out var id) && Uri.TryCreate(
            $"https://{ModrinthHost}/project/{Uri.EscapeDataString(id)}",
            UriKind.Absolute,
            out var url)
            ? url
            : null;

    /// <summary>The canonical CurseForge page from an API-provided website link or a mod slug. A
    /// website link wins; a slug is only turned into a page when the project is a known mod class
    /// or its class was omitted.</summary>
    public static Uri? CurseForge(string? websiteUrl, string? slug, int? classId = null)
    {
        if (TryOfficialCurseForge(websiteUrl, out var official))
            return official;
        if (classId is { } knownClass && knownClass != ModsClassId)
            return null;
        if (!TryIdentifier(slug, out var id))
            return null;
        return Uri.TryCreate(
            $"https://{CurseForgeHost}{CurseForgeModsPath}{Uri.EscapeDataString(id)}",
            UriKind.Absolute,
            out var url)
            ? url
            : null;
    }

    /// <summary>Resolves the project link for a provider:id pair, preferring a validated canonical
    /// link already carried on the artifact and otherwise deriving one only for Modrinth.</summary>
    public static Uri? Resolve(string? provider, string? projectId, Uri? known = null)
    {
        if (IsOfficial(provider, known))
            return Canonical(known!);
        return Normalize(provider) switch
        {
            ModSearchSources.Modrinth => Modrinth(projectId),
            _ => null,
        };
    }

    /// <summary>Resolves a project link from either a precomputed search hit URL or the provider
    /// and id, validating the precomputed value before exposing it.</summary>
    public static Uri? Resolve(string? provider, string? projectId, string? known)
    {
        Uri? parsed = null;
        if (Uri.TryCreate(known, UriKind.Absolute, out var candidate))
            parsed = candidate;
        return Resolve(provider, projectId, parsed);
    }

    /// <summary>True when the URI is an official project page for this catalog, using HTTPS, the
    /// default port, no credentials, and a project path on the provider's public host.</summary>
    public static bool IsOfficial(string? provider, Uri? url)
    {
        if (url is null || !url.IsAbsoluteUri
            || url.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(url.UserInfo)
            || !url.IsDefaultPort)
        {
            return false;
        }

        var host = url.Host.TrimEnd('.').ToLowerInvariant();
        var path = url.AbsolutePath;
        if (path.Length == 0 || path.Contains("..", StringComparison.Ordinal)
            || path.Contains('\\'))
        {
            return false;
        }

        return Normalize(provider) switch
        {
            ModSearchSources.Modrinth => host == ModrinthHost && IsModrinthPath(path),
            ModSearchSources.CurseForge => (host == CurseForgeHost || host == CurseForgeApexHost)
                && IsCurseForgePath(path),
            _ => false,
        };
    }

    private static Uri Canonical(Uri url)
    {
        var path = url.AbsolutePath.TrimEnd('/');
        var host = url.Host.TrimEnd('.').ToLowerInvariant();
        if (host == CurseForgeApexHost)
            host = CurseForgeHost;
        return new Uri($"https://{host}{path}");
    }

    private static bool IsModrinthPath(string path) =>
        IsSingleSegment(path, "/project/")
        || IsSingleSegment(path, "/mod/")
        || IsSingleSegment(path, "/modpack/");

    private static bool IsCurseForgePath(string path) =>
        IsSingleSegment(path, "/minecraft/mc-mods/")
        || IsSingleSegment(path, "/minecraft/modpacks/");

    private static bool IsSingleSegment(string path, string prefix)
    {
        var trimmed = path.TrimEnd('/');
        return trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && trimmed.Length > prefix.Length
            && trimmed.IndexOf('/', prefix.Length) < 0;
    }

    private static bool TryOfficialCurseForge(string? value, out Uri url)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var candidate)
            && IsOfficial(ModSearchSources.CurseForge, candidate))
        {
            url = Canonical(candidate);
            return true;
        }
        url = null!;
        return false;
    }

    private static bool TryIdentifier(string? value, out string id)
    {
        id = value?.Trim() ?? string.Empty;
        if (id.Length is 0 or > 256)
        {
            id = string.Empty;
            return false;
        }
        foreach (var character in id)
        {
            if (char.IsControl(character) || char.IsWhiteSpace(character))
            {
                id = string.Empty;
                return false;
            }
        }
        return true;
    }

    private static string Normalize(string? provider) =>
        string.IsNullOrWhiteSpace(provider) ? string.Empty : provider.Trim().ToLowerInvariant();
}
