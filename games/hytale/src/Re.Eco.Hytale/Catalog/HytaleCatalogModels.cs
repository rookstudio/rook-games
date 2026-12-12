namespace Re.Eco.Hytale;

/// <summary>The catalogs this ecosystem can read. The token is part of every stable content id,
/// so a selection such as <c>modifold:example</c> never depends on which catalog answered first.</summary>
public static class HytaleCatalogSources
{
    /// <summary>The Modifold public API; it needs no account or key.</summary>
    public const string Modifold = "modifold";

    /// <summary>The CurseForge v1 API; it needs the user's own key.</summary>
    public const string CurseForge = "curseforge";

    /// <summary>Normalizes a catalog token, returning false for an unknown catalog.</summary>
    public static bool TryNormalize(string? value, out string source)
    {
        if (string.Equals(value?.Trim(), Modifold, StringComparison.OrdinalIgnoreCase))
        {
            source = Modifold;
            return true;
        }

        if (string.Equals(value?.Trim(), CurseForge, StringComparison.OrdinalIgnoreCase))
        {
            source = CurseForge;
            return true;
        }

        source = Modifold;
        return false;
    }
}

/// <summary>How one catalog project relates to another. Only <see cref="Required"/> joins the
/// install closure; the other kinds are shown to a person and never silently installed.</summary>
public enum HytaleDependencyKind
{
    /// <summary>The project needs the dependency at run time.</summary>
    Required,

    /// <summary>The project works without the dependency but suggests it.</summary>
    Optional,

    /// <summary>The project refuses to run beside the dependency.</summary>
    Incompatible,

    /// <summary>The dependency is shipped inside the project archive.</summary>
    Embedded,
}

/// <summary>One declared dependency edge. <see cref="VersionId"/> pins an exact file when the
/// project published one; otherwise the resolver chooses the newest compatible file.</summary>
public sealed record HytaleCatalogDependency(
    string ProjectId,
    string? VersionId,
    HytaleDependencyKind Kind,
    string? Slug = null,
    string? Title = null,
    string? IconUrl = null,
    string? VersionNumber = null);

/// <summary>One downloadable project version. It is immutable evidence: the resolver and the
/// installer never derive a URL or a version from a project title.</summary>
public sealed record HytaleCatalogFile(
    string Id,
    string Version,
    string? DownloadUrl,
    string? FileName,
    long SizeBytes,
    DateTimeOffset? CreatedAt,
    string ReleaseChannel,
    IReadOnlyList<string> GameVersions,
    long Downloads,
    IReadOnlyList<HytaleCatalogDependency> Dependencies)
{
    /// <summary>The catalog's SHA-256 for this file, lower-case hexadecimal, when it publishes
    /// one. A null digest means the installer can only check the size.</summary>
    public string? Sha256 { get; init; }

    /// <summary>The catalog's SHA-1 for this file, lower-case hexadecimal, when that is the only
    /// digest it publishes (CurseForge does this for some files).</summary>
    public string? Sha1 { get; init; }
}

/// <summary>One catalog project as returned by a search or a project read.</summary>
public sealed record HytaleCatalogProject(
    string Source,
    string Id,
    string Slug,
    string Title,
    string Summary,
    string? IconUrl,
    long Downloads,
    DateTimeOffset? UpdatedAt,
    IReadOnlyList<string> Tags,
    IReadOnlyList<string> GameVersions,
    string? Owner,
    string? OwnerAvatarUrl,
    IReadOnlyList<string> Gallery,
    IReadOnlyList<HytaleCatalogFile> Files)
{
    /// <summary>The stable content id, <c>source:project</c>.</summary>
    public string Key => $"{Source}:{Id}";
}

/// <summary>One bounded catalog page. <see cref="HasMore"/> is the provider's answer, not a
/// guess from the page size.</summary>
public sealed record HytaleCatalogSearch(
    IReadOnlyList<HytaleCatalogProject> Projects,
    int Page,
    bool HasMore);

/// <summary>One catalog search. <see cref="Search"/> is free text; an empty value lists what the
/// catalog offers. <see cref="Tags"/> and <see cref="GameVersion"/> narrow the provider query when
/// it supports them.</summary>
public sealed record HytaleCatalogQuery(
    string Source = HytaleCatalogSources.Modifold,
    string Search = "",
    int Page = 1,
    int Limit = 20,
    string? Sort = null,
    IReadOnlyList<string>? Tags = null,
    string? GameVersion = null);

/// <summary>A catalog transport or payload failure. <see cref="Status"/> is the HTTP status when
/// the failure came from a response, so a resolver can distinguish a missing project from an
/// outage without parsing prose.</summary>
public sealed class HytaleCatalogException : HytaleException
{
    /// <summary>Creates one catalog failure.</summary>
    public HytaleCatalogException(string message, int? status = null)
        : base(message)
    {
        Status = status;
    }

    /// <summary>Creates one catalog failure with its cause.</summary>
    public HytaleCatalogException(string message, int? status, Exception inner)
        : base(message, inner)
    {
        Status = status;
    }

    /// <summary>The HTTP status, or null when the failure happened before a response.</summary>
    public int? Status { get; }
}
